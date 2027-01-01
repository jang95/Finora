using System.Text.Json;
using Finora.Api.Auth;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Finora.Api.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Finora.Api.Services.Ai;

// AI 월간 분석의 규칙 (결정 D38, D39): 동의, 하루 횟수, 진행 중 확인, 접수 → (뒤에서) 입력 만들기 → AI 호출 → 검사 → 저장.
// db.AiMonthlyReports는 Global Query Filter로 "현재 사용자 것"만 보인다 → 남의 분석을 읽거나 덮어쓸 수 없다.
//
// 결정 D39부터 두 단계로 나뉜다:
//   1) RequestAsync (POST 요청 안): 검사 후 그 달 행을 "generating"으로 만들고 대기열에 넣는다 → 202
//   2) ProcessAsync (AiGenerationWorker 안, 요청 없음): AI를 불러 결과를 저장하거나 "failed"로 표시한다.
//      이때 현재 사용자는 작업자가 정해 준 값이다 (CurrentUser.UseBackgroundUser 설명 참고)
public class AiReportService(
    FinoraDbContext db,
    CurrentUser currentUser,
    TimeProvider time,
    IOptions<AiOptions> options,
    AiInputBuilder inputBuilder,
    IAiAnalysisClient aiClient,
    AiGenerationQueue queue,
    ILogger<AiReportService> logger)
{
    // 저장·응답에 쓰는 JSON 규칙 (camelCase). AiReportContent ↔ ResultJson
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private const string ConsentRequiredMessage = "설정에서 AI 분석 사용에 동의해야 합니다.";

    // 실패 코드·문구 (화면은 errorMessage를 그대로 보여 준다)
    public const string FailedCode = "ai_failed";
    public const string FailedMessage = "AI 분석을 만들지 못했습니다. 잠시 후 다시 시도하세요.";
    private const string UnavailableCode = "ai_unavailable";
    private const string UnverifiedCode = "ai_unverified";

    // "generating"이 이만큼(제한 시간 + 5분) 지나도 끝나지 않으면 작업이 사라진 것으로 보고 실패로 바꾼다 (ExpireStaleAsync)
    private const int StaleMarginMinutes = 5;
    private const string TimeoutMessage = "AI 응답이 너무 오래 걸립니다. 잠시 후 다시 시도하세요.";

    private AiOptions Options => options.Value;

    private string UserId => currentUser.Id ?? throw new InvalidOperationException("로그인한 사용자가 없습니다.");

    public async Task<AiStatusResponse> GetStatusAsync(CancellationToken cancellationToken)
    {
        await ExpireStaleAsync(cancellationToken);
        var user = await LoadUserAsync(cancellationToken);
        var today = KoreaTime.Today(time);
        var usedToday = user.AiRequestDate == today ? user.AiRequestCount : 0;
        // 지금 만들어지는 달 (Global Query Filter로 내 행만. 한 사용자에 최대 하나 — RequestAsync가 409로 막는다)
        var generating = await db.AiMonthlyReports.AsNoTracking()
            .Where(r => r.Status == AiReportStatus.Generating)
            .Select(r => new AiGeneratingMonth(r.Year, r.Month))
            .FirstOrDefaultAsync(cancellationToken);
        return new AiStatusResponse(Options.IsConfigured, user.AiConsentAt is not null, user.AiConsentAt, Options.DailyLimitPerUser, usedToday,
            Options.ProviderName, generating);
    }

    public async Task<AiConsentResponse> GetConsentAsync(CancellationToken cancellationToken)
    {
        var user = await LoadUserAsync(cancellationToken);
        return new AiConsentResponse(user.AiConsentAt is not null, user.AiConsentAt);
    }

    // 동의 켜기/끄기. 이미 켜져 있으면 처음 동의한 시각을 그대로 둔다.
    // 끄면 저장된 AI 분석을 모두 지운다 (개인정보 최소화: 동의를 거두면 AI가 만든 결과도 남기지 않는다). 만드는 중인 행도 지운다 —
    // 뒤에서 만들던 분석은 끝났을 때 행·동의가 없으니 저장하지 않고 버린다 (SaveCompletedAsync)
    public async Task<AiConsentResponse> SetConsentAsync(bool enabled, CancellationToken cancellationToken)
    {
        var userId = UserId;
        if (enabled)
        {
            var now = time.GetUtcNow().UtcDateTime;
            // ExecuteUpdateAsync: 엔티티를 불러오지 않고 UPDATE 문 하나를 바로 실행한다
            // ?? : 값이 null일 때만 오른쪽 값 → 이미 동의했으면 기존 시각 유지
            // ConcurrencyStamp: Identity가 사용자 행을 통째로 저장할 때(비밀번호 변경 등) "그사이 누가 바꿨는지" 확인하는 값.
            // ExecuteUpdate는 이 값을 자동으로 바꾸지 않으므로 직접 바꿔 준다 → 예전 값으로 만든 Identity 저장이 우리 변경을 덮어쓰지 못하고 충돌로 실패한다
            await db.Users.Where(u => u.Id == userId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.AiConsentAt, u => u.AiConsentAt ?? now)
                    .SetProperty(u => u.ConcurrencyStamp, Guid.NewGuid().ToString()), cancellationToken);
        }
        else
        {
            // 트랜잭션: 두 작업(동의 해제 + 분석 삭제)을 한 묶음으로. 중간에 실패하면 둘 다 없던 일이 된다
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // 사용자 행을 먼저 UPDATE한다 → 이 행이 트랜잭션 끝까지 잠긴다. 분석 접수·저장(LockUserConsentAsync)도 같은 행을 잠그고 동의를 확인하므로
            //   - 해제가 먼저 잠그면: 저장 쪽은 해제가 끝날 때까지 기다렸다가 "동의 없음"을 보고 저장하지 않는다
            //   - 저장이 먼저 잠그면: 해제 쪽이 기다렸다가, 저장이 끝난 뒤 아래 DELETE가 방금 저장된 분석까지 지운다
            await db.Users.Where(u => u.Id == userId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.AiConsentAt, (DateTime?)null)
                    .SetProperty(u => u.ConcurrencyStamp, Guid.NewGuid().ToString()), cancellationToken);
            // ExecuteDeleteAsync: DELETE 문 하나. Global Query Filter가 붙어서 내 분석만 지운다
            await db.AiMonthlyReports.ExecuteDeleteAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        return await GetConsentAsync(cancellationToken);
    }

    // 그 달의 분석 행 (상태 + 마지막 성공 결과). 없으면 404. 화면은 status가 generating인 동안 이것을 몇 초마다 다시 부른다
    public async Task<ServiceResult<AiReportResponse>> GetReportAsync(int year, int month, CancellationToken cancellationToken)
    {
        await ExpireStaleAsync(cancellationToken);
        var report = await db.AiMonthlyReports.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Year == year && r.Month == month, cancellationToken);
        return report is null ? ServiceResult<AiReportResponse>.NotFound() : ServiceResult<AiReportResponse>.Ok(ToResponse(report));
    }

    // AI에 보낼 입력 미리보기 (동의 전에도 볼 수 있다 — 무엇을 보내는지 보고 동의하도록). 실제 전송과 같은 JSON 문자열
    public async Task<AiOutcome<string>> PreviewAsync(int year, int month, CancellationToken cancellationToken)
    {
        if (ValidateMonth<string>(year, month) is { } error) return error;
        var input = await inputBuilder.BuildAsync(year, month, cancellationToken);
        return AiOutcome<string>.Ok(AiInputBuilder.ToJson(input));
    }

    // 분석 요청 접수 (POST). 검사 순서: 달 → 설정 → 동의 → 진행 중 → 하루 횟수 → "generating" 저장 → 대기열.
    // AI는 여기서 부르지 않는다 — 몇 분 걸리므로 작업자(AiGenerationWorker)가 뒤에서 부른다 (결정 D39)
    public async Task<AiOutcome<AiReportResponse>> RequestAsync(int year, int month, CancellationToken cancellationToken)
    {
        if (ValidateMonth<AiReportResponse>(year, month) is { } error) return error;
        if (!Options.IsConfigured)
            return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status503ServiceUnavailable, "not_configured", "AI 분석이 설정되지 않았습니다.");

        var userId = UserId;
        // 동의·진행 중·하루 횟수 확인과 "generating" 저장을 한 트랜잭션으로 묶고, 사용자 행을 잠근 채로 한다.
        // 같은 사용자의 요청 두 개가 동시에 와도 두 번째는 첫 번째가 끝날 때까지 기다렸다가 "진행 중"을 보고 409가 된다
        // (예전에는 서버 메모리의 문(AiGenerationGate)으로 막았지만, 이제 상태가 DB에 있으므로 DB로 확인한다)
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockUserConsentAsync(userId, cancellationToken))
            return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status403Forbidden, "consent_required", ConsentRequiredMessage);

        // 어느 달이든 이 사용자의 분석이 만들어지는 중이면 거절 (작업자는 하나씩 처리하므로 줄을 길게 세우지 않는다).
        // 너무 오래된 "generating"은 먼저 실패로 바꿔서, 작업이 사라진 경우에도 사용자가 서버 재시작까지 막히지 않게 한다
        await ExpireStaleAsync(cancellationToken);
        if (await db.AiMonthlyReports.AnyAsync(r => r.Status == AiReportStatus.Generating, cancellationToken))
            return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status409Conflict, "in_progress", "AI 분석을 만드는 중입니다. 잠시 후 다시 확인하세요.");

        if (!await TryUseDailyQuotaAsync(userId, cancellationToken))
            return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status429TooManyRequests, "daily_limit",
                $"AI 분석은 하루 {Options.DailyLimitPerUser}번까지 만들 수 있습니다. 내일 다시 시도하세요.");

        // 같은 달 행이 있으면 상태만 바꾸고(이전 성공 결과는 그대로 둔다), 없으면 새로 만든다 (upsert)
        var report = await db.AiMonthlyReports.SingleOrDefaultAsync(r => r.Year == year && r.Month == month, cancellationToken);
        if (report is null)
        {
            report = new AiMonthlyReport { UserId = userId, Year = year, Month = month };
            db.AiMonthlyReports.Add(report);
        }
        report.Status = AiReportStatus.Generating;
        report.RequestedAt = NowForDb();
        report.ErrorCode = null;
        report.ErrorMessage = null;
        // 여기부터는 요청이 취소돼도(사용자가 화면을 떠남) 끝까지 한다 (CancellationToken.None).
        // 저장·커밋 도중 취소되면 하루 횟수만 쓰고 분석은 안 만들어지거나, "generating" 행만 남고 작업이 대기열에 안 들어갈 수 있다
        await db.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);

        // 커밋한 뒤에 대기열에 넣는다 → 작업자가 꺼냈을 때 "generating" 행이 반드시 DB에 있다 (Enqueue는 기다리지 않고 바로 끝난다)
        queue.Enqueue(new AiGenerationJob(userId, year, month, report.RequestedAt));
        return AiOutcome<AiReportResponse>.Ok(ToResponse(report));
    }

    // 뒤에서 분석 하나 만들기 (AiGenerationWorker가 부른다. 현재 사용자 = 작업을 요청한 사용자).
    // 성공하면 결과 저장 + completed, 실패하면 failed + 코드·문구.
    // 그사이 동의를 끄거나 행이 지워졌거나, 이 작업이 "지난 작업"이 됐으면(새 요청·시간 초과 처리) 아무것도 남기지 않는다 (AiGenerationJob 설명 참고)
    public async Task ProcessAsync(AiGenerationJob job, CancellationToken stoppingToken)
    {
        var userId = UserId;
        // 제한 시간: 설정(분) 또는 앱 종료 중 먼저 오는 것. CreateLinkedTokenSource: 두 토큰 중 하나라도 취소되면 함께 취소되는 토큰
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(Options.GenerateTimeoutMinutes));

        // 로컬 모델(Ollama)은 숫자를 잘못 옮기는 일이 가끔 있어서, 요약 숫자 검사에서 떨어지면 같은 작업 안에서 한 번 더 만든다.
        // 무료라 다시 해도 비용이 없다 (하루 횟수도 1번으로 센다). Claude는 요청마다 비용이 들어 다시 하지 않는다
        var attempts = Options.UsesOllama ? 2 : 1;
        AiCompletion completion = null!;
        (string? Code, string? Message, AiReportContent? Content) checkedResult = default;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                // AI를 부르기 직전에 이 작업이 아직 유효한지 본다: 동의가 있고, 행이 "generating"이고 이 작업의 요청 시각과 같아야 한다.
                // 대기열에서 기다리는 사이 동의를 끄거나 시간 초과로 실패 처리됐으면 AI를 부르지 않고 끝낸다 (몇 분짜리 헛일을 막는다)
                if (!await HasConsentAsync(userId, timeout.Token) || !await IsCurrentAsync(job, timeout.Token))
                {
                    logger.LogInformation("AI 분석 작업 건너뜀: 동의 없음 또는 지난 작업");
                    return;
                }
                var input = await inputBuilder.BuildAsync(job.Year, job.Month, timeout.Token);
                completion = await aiClient.CompleteAsync(AiReportParser.SystemPrompt, AiInputBuilder.ToJson(input), AiReportParser.Schema, timeout.Token);
                checkedResult = Check(completion, input);
            }
            catch (AiClientException ex)
            {
                var (code, message) = ex.Failure switch
                {
                    AiClientFailure.Busy => ("ai_busy", "AI 서비스가 바쁩니다. 잠시 후 다시 시도하세요."),
                    // 키·결제·권한·주소 문제: 사용자가 고칠 수 없으니 관리자에게 알리도록 안내. 키 값은 어디에도 쓰지 않는다
                    AiClientFailure.Unauthorized => ("ai_config_error", "AI 분석 설정에 문제가 있습니다. 관리자에게 알려 주세요."),
                    AiClientFailure.Timeout => ("ai_timeout", TimeoutMessage),
                    // 로컬 AI 서버(Ollama)가 꺼져 있거나 모델이 없음 (결정 D39)
                    AiClientFailure.Unreachable => (UnavailableCode, "AI 서버에 연결할 수 없습니다. 관리자에게 알려 주세요."),
                    _ => (FailedCode, FailedMessage),
                };
                // 서버가 꺼져 있던 경우는 분석을 만들려는 시도조차 못 했으므로 하루 횟수를 돌려준다 (사용자 잘못이 아니다)
                if (await MarkFailedAsync(job, code, message, CancellationToken.None) && code == UnavailableCode)
                    await RefundDailyQuotaAsync(userId, job.RequestedAt);
                return;
            }
            // 제한 시간이 지난 경우 (앱 종료로 취소된 경우는 제외 — 그건 작업자가 받아서 끝낸다)
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
            {
                await MarkFailedAsync(job, "ai_timeout", TimeoutMessage, CancellationToken.None);
                return;
            }

            if (checkedResult.Code != UnverifiedCode) break;
            if (attempt < attempts) logger.LogInformation("AI 분석 요약 숫자 검사 실패 — 한 번 더 만듭니다");
        }

        if (checkedResult.Content is null)
        {
            await MarkFailedAsync(job, checkedResult.Code!, checkedResult.Message!, CancellationToken.None);
            return;
        }
        // 저장은 제한 시간과 상관없이 끝낸다 (CancellationToken.None) — 이미 몇 분 들여 만든 결과를 잃지 않게
        if (!await SaveCompletedAsync(userId, job, checkedResult.Content, completion, CancellationToken.None))
            logger.LogInformation("AI 분석 결과를 버림: 동의 없음 또는 지난 작업");
    }

    // AI 답 검사: 거절 → 길이 초과 → JSON 모양 → 숫자 대조. 통과하면 content, 아니면 실패 코드·문구
    private (string? Code, string? Message, AiReportContent? Content) Check(AiCompletion completion, AiInput input)
    {
        // 거절: 분류만 로그에 남긴다 (데이터·설명 문장은 남기지 않는다)
        if (completion.StopReason == "refusal")
        {
            logger.LogWarning("AI 분석 거절: {Category}", completion.RefusalCategory ?? "(none)");
            return ("ai_refused", "AI가 이번 분석을 만들지 못했습니다.", null);
        }
        // 길이 초과로 잘린 답은 JSON이 깨져 있으므로 다시 시도하지 않고 실패로 처리한다
        if (completion.StopReason == "max_tokens")
        {
            logger.LogWarning("AI 분석이 최대 길이에서 잘림 (output {OutputTokens} tokens)", completion.OutputTokens);
            return (FailedCode, FailedMessage, null);
        }

        var parsed = AiReportParser.Parse(completion.Text);
        if (parsed is null)
        {
            // 답 내용은 로그에 남기지 않는다 (금액 등이 들어 있을 수 있다). 길이만
            logger.LogWarning("AI 분석 답의 형식이 맞지 않음 (length {Length})", completion.Text.Length);
            return ("ai_invalid", "AI 분석 결과를 읽지 못했습니다. 다시 시도하세요.", null);
        }

        // 숫자 대조 (결정 D39, AiNumberVerifier 설명 참고). 로그에는 개수만
        var verified = AiNumberVerifier.Verify(parsed, input);
        if (verified.Content is null)
        {
            logger.LogWarning("AI 분석 요약의 숫자를 확인하지 못함 (checked {Checked})", verified.CheckedNumbers);
            return (UnverifiedCode, "AI 답의 숫자를 확인하지 못했습니다. 다시 분석해 주세요.", null);
        }
        if (verified.DroppedItems > 0)
            logger.LogInformation("AI 분석에서 숫자를 확인하지 못한 항목 {Dropped}개를 뺌 (checked {Checked})", verified.DroppedItems, verified.CheckedNumbers);
        return (null, null, verified.Content);
    }

    // 실패로 표시한다. 이 작업이 만든 행(같은 달, "generating", 같은 요청 시각)만 바꾼다 — 바꿨으면 true.
    // 동의를 꺼서 행이 지워졌거나 새 요청이 행을 다시 썼으면 0행이 바뀌고 끝난다.
    // UPDATE 한 문장이라 따로 잠그지 않아도 동의 해제(DELETE)와 섞이지 않는다
    public async Task<bool> MarkFailedAsync(AiGenerationJob job, string code, string message, CancellationToken cancellationToken)
    {
        var updated = await db.AiMonthlyReports
            .Where(r => r.Year == job.Year && r.Month == job.Month
                && r.Status == AiReportStatus.Generating && r.RequestedAt == job.RequestedAt)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, AiReportStatus.Failed)
                .SetProperty(r => r.ErrorCode, code)
                .SetProperty(r => r.ErrorMessage, message), cancellationToken);
        return updated > 0;
    }

    // ---- 내부 도우미 ----

    // 이 작업이 아직 그 행의 "지금 작업"인지 (AiGenerationJob 설명 참고)
    private Task<bool> IsCurrentAsync(AiGenerationJob job, CancellationToken cancellationToken) =>
        db.AiMonthlyReports.AnyAsync(r => r.Year == job.Year && r.Month == job.Month
            && r.Status == AiReportStatus.Generating && r.RequestedAt == job.RequestedAt, cancellationToken);

    // 결과 저장 + completed. 동의가 없거나, 행이 없거나(동의 해제로 지워짐), 이 작업이 지난 작업이면 저장하지 않고 false.
    // 동의 확인과 저장 사이에 해제가 끼어들지 않게, 트랜잭션 안에서 사용자 행을 잠그고(FOR UPDATE) 확인한다 (SetConsentAsync 설명 참고)
    private async Task<bool> SaveCompletedAsync(
        string userId, AiGenerationJob job, AiReportContent content, AiCompletion completion, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockUserConsentAsync(userId, cancellationToken)) return false;

        var report = await db.AiMonthlyReports.SingleOrDefaultAsync(r => r.Year == job.Year && r.Month == job.Month, cancellationToken);
        if (report is null || report.Status != AiReportStatus.Generating || report.RequestedAt != job.RequestedAt) return false;

        report.Status = AiReportStatus.Completed;
        report.ErrorCode = null;
        report.ErrorMessage = null;
        report.ResultJson = JsonSerializer.Serialize(content, JsonOptions);
        report.Model = completion.Model.Length <= 64 ? completion.Model : completion.Model[..64];
        report.InputTokens = completion.InputTokens;
        report.OutputTokens = completion.OutputTokens;
        report.CreatedAt = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    // 버려진 "generating"을 시간 초과 실패로 바꾼다. 내 행만 (Global Query Filter).
    // 버려졌다 = 요청 후 제한 시간 + 5분이 지났고, 그 작업이 대기열에서 기다리거나 처리 중이지도 않다 (AiGenerationQueue.IsActive).
    //   다른 사용자 작업 뒤에서 오래 기다리는 작업은 건드리지 않는다. 처리 중인 작업은 작업자가 자기 제한 시간으로 끝낸다.
    //   작업이 사라진 경우(예상하지 못한 오류 등)에도 사용자가 서버 재시작까지 409로 막히지 않게 한다
    private async Task ExpireStaleAsync(CancellationToken cancellationToken)
    {
        var cutoff = time.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(Options.GenerateTimeoutMinutes + StaleMarginMinutes);
        var candidates = await db.AiMonthlyReports.AsNoTracking()
            .Where(r => r.Status == AiReportStatus.Generating && r.RequestedAt < cutoff)
            .Select(r => new { r.Year, r.Month, r.RequestedAt })
            .ToListAsync(cancellationToken);
        if (candidates.Count == 0) return;

        var userId = UserId;
        foreach (var c in candidates)
        {
            if (queue.IsActive(new AiGenerationJob(userId, c.Year, c.Month, c.RequestedAt))) continue;
            // 그사이 작업자가 끝냈으면 상태·요청 시각이 달라져 0행이 바뀐다
            await db.AiMonthlyReports
                .Where(r => r.Year == c.Year && r.Month == c.Month
                    && r.Status == AiReportStatus.Generating && r.RequestedAt == c.RequestedAt)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, AiReportStatus.Failed)
                    .SetProperty(r => r.ErrorCode, "ai_timeout")
                    .SetProperty(r => r.ErrorMessage, TimeoutMessage), cancellationToken);
        }
    }

    // 하루 횟수 1회 돌려주기 (AI 서버에 연결조차 못 한 실패, 결정 D39). 요청한 날(한국 날짜)과 지금 기록된 날이 같을 때만,
    // 0 밑으로는 내려가지 않게 UPDATE 한 문장으로 한다 (TryUseDailyQuotaAsync와 같은 방식)
    private async Task RefundDailyQuotaAsync(string userId, DateTime requestedAt)
    {
        var requestDate = KoreaTime.DateOf(requestedAt);
        await db.Users
            .Where(u => u.Id == userId && u.AiRequestDate == requestDate && u.AiRequestCount > 0)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.AiRequestCount, u => u.AiRequestCount - 1)
                .SetProperty(u => u.ConcurrencyStamp, Guid.NewGuid().ToString()), CancellationToken.None);
    }

    // DB에 저장할 "지금" (UTC). PostgreSQL timestamp는 마이크로초(백만분의 1초)까지만 저장하고 .NET DateTime은 그보다 10배 더 잘게 센다.
    // 저장하면서 끝자리가 잘리면 작업이 가진 값과 DB 값이 달라져 "같은 요청인지" 비교가 틀리므로 미리 마이크로초로 자른다
    private DateTime NowForDb()
    {
        var now = time.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - now.Ticks % 10, DateTimeKind.Utc);
    }

    // 트랜잭션 안에서 사용자 행을 잠그고(FOR UPDATE) 동의했는지 돌려준다.
    // SqlQuery<T>: 직접 쓴 SQL의 결과를 받는다. 결과 열 이름을 "Value"로 맞추면 값 하나짜리 목록이 된다.
    // {userId}는 글자로 붙지 않고 SQL 매개변수로 전달된다 (SQL injection 방지).
    // FOR UPDATE: 이 행을 트랜잭션이 끝날 때까지 잠근다 → 동의 해제 UPDATE·같은 사용자의 다른 접수는 우리가 끝날 때까지 기다린다.
    // ToListAsync로 그대로 실행한다 (FirstAsync처럼 EF가 SQL을 감싸면 FOR UPDATE가 바깥에 붙지 않는다)
    private async Task<bool> LockUserConsentAsync(string userId, CancellationToken cancellationToken)
    {
        var consent = await db.Database
            .SqlQuery<DateTime?>($"""SELECT "AiConsentAt" AS "Value" FROM "AspNetUsers" WHERE "Id" = {userId} FOR UPDATE""")
            .ToListAsync(cancellationToken);
        return consent is [not null]; // 목록 패턴: 정확히 1개이고 그 값이 null이 아닐 때만 true
    }

    private async Task<bool> HasConsentAsync(string userId, CancellationToken cancellationToken) =>
        await db.Users.Where(u => u.Id == userId).Select(u => u.AiConsentAt).SingleAsync(cancellationToken) is not null;

    // 하루 횟수 1회 사용. UPDATE 한 문장 안에서 "오늘 횟수가 한도 미만인지 확인 + 1 증가"를 같이 해서,
    // 두 요청이 동시에 와도 한도를 넘지 않는다 (조회 후 저장으로 나누면 그 사이에 다른 요청이 끼어들 수 있다).
    // 날짜가 바뀌었으면 1부터 다시 센다. 고친 행이 0개면 한도 초과
    private async Task<bool> TryUseDailyQuotaAsync(string userId, CancellationToken cancellationToken)
    {
        var today = KoreaTime.Today(time);
        var limit = Options.DailyLimitPerUser;
        var updated = await db.Users
            .Where(u => u.Id == userId && (u.AiRequestDate != today || u.AiRequestCount < limit))
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.AiRequestCount, u => u.AiRequestDate == today ? u.AiRequestCount + 1 : 1)
                .SetProperty(u => u.AiRequestDate, today)
                .SetProperty(u => u.ConcurrencyStamp, Guid.NewGuid().ToString()), cancellationToken);
        return updated > 0;
    }

    // 분석할 수 있는 달인지: 1~12월, 저장할 수 있는 연도(DateRules), 이번 달까지 (아직 오지 않은 달은 데이터가 없다)
    private AiOutcome<T>? ValidateMonth<T>(int year, int month)
    {
        if (year < DateRules.MinYear || year > DateRules.MaxYear)
            return AiOutcome<T>.Invalid("year", "분석할 수 없는 연도입니다.");
        if (month < 1 || month > 12)
            return AiOutcome<T>.Invalid("month", "월은 1~12 사이여야 합니다.");
        var today = KoreaTime.Today(time);
        if (new DateOnly(year, month, 1) > new DateOnly(today.Year, today.Month, 1))
            return AiOutcome<T>.Invalid("month", "아직 오지 않은 달은 분석할 수 없습니다.");
        return null;
    }

    // AsNoTracking: 읽기만 한다. 위의 ExecuteUpdate로 바뀐 값을 바로 다시 읽어도 예전 값이 남지 않게 추적하지 않는다
    private Task<FinoraUser> LoadUserAsync(CancellationToken cancellationToken)
    {
        var userId = UserId;
        return db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, cancellationToken);
    }

    // 상태는 화면과 맞춰 소문자로 보낸다 ("generating" / "completed" / "failed")
    private static AiReportResponse ToResponse(AiMonthlyReport report) => new(
        report.Year,
        report.Month,
        report.Status.ToString().ToLowerInvariant(),
        report.ResultJson is null ? null : JsonSerializer.Deserialize<AiReportContent>(report.ResultJson, JsonOptions),
        report.ResultJson is null ? null : report.Model,
        report.ResultJson is null ? null : report.CreatedAt,
        report.RequestedAt,
        report.Status == AiReportStatus.Failed ? report.ErrorCode : null,
        report.Status == AiReportStatus.Failed ? report.ErrorMessage : null);
}

// AI 작업 결과: 성공(값) / 입력칸 오류(400) / 그 밖의 실패(상태 코드 + 구분 코드 + 문구).
// ServiceResult(404·400·409)로는 403·429·503 같은 경우를 나타낼 수 없어서 AI 기능 전용으로 둔다.
// Code: 화면이 경우를 구분하는 짧은 영문 값 (응답 ProblemDetails의 "code")
public class AiOutcome<T>
{
    public T? Value { get; private init; }
    public Dictionary<string, string[]>? Errors { get; private init; }
    public int? FailureStatus { get; private init; }
    public string? FailureCode { get; private init; }
    public string? FailureMessage { get; private init; }

    public static AiOutcome<T> Ok(T value) => new() { Value = value };
    public static AiOutcome<T> Invalid(string field, string message) => new() { Errors = new() { [field] = [message] } };
    public static AiOutcome<T> Fail(int status, string code, string message) =>
        new() { FailureStatus = status, FailureCode = code, FailureMessage = message };
}
