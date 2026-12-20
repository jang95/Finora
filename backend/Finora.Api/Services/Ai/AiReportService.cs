using System.Text.Json;
using Finora.Api.Auth;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Finora.Api.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Finora.Api.Services.Ai;

// AI 월간 분석의 규칙 (결정 D38): 동의, 하루 횟수, 동시 실행, 입력 만들기 → AI 호출 → 검사 → 저장.
// db.AiMonthlyReports는 Global Query Filter로 "현재 사용자 것"만 보인다 → 남의 분석을 읽거나 덮어쓸 수 없다.
public class AiReportService(
    FinoraDbContext db,
    CurrentUser currentUser,
    TimeProvider time,
    IOptions<AiOptions> options,
    AiInputBuilder inputBuilder,
    IAiAnalysisClient aiClient,
    AiGenerationGate gate,
    ILogger<AiReportService> logger)
{
    // 저장·응답에 쓰는 JSON 규칙 (camelCase). AiReportContent ↔ ResultJson
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // 입력 만들기 + AI 호출 전체의 제한 시간. SDK의 한 번 시도 제한(4분) × 최대 2번 시도(재시도 1번) = 8분 + 재시도 대기보다 길게 둔다.
    // 이보다 짧으면 SDK가 아직 기다리는(그리고 비용이 들 수 있는) 시도를 Finora가 먼저 끊어 버린다 (AnthropicAiAnalysisClient.AttemptTimeout)
    private static readonly TimeSpan GenerateTimeout = TimeSpan.FromMinutes(10);

    private const string ConsentRequiredMessage = "설정에서 AI 분석 사용에 동의해야 합니다.";
    private const string TimeoutMessage = "AI 응답이 너무 오래 걸립니다. 잠시 후 다시 시도하세요.";

    private AiOptions Options => options.Value;

    private string UserId => currentUser.Id ?? throw new InvalidOperationException("로그인한 사용자가 없습니다.");

    public async Task<AiStatusResponse> GetStatusAsync(CancellationToken cancellationToken)
    {
        var user = await LoadUserAsync(cancellationToken);
        var today = KoreaTime.Today(time);
        var usedToday = user.AiRequestDate == today ? user.AiRequestCount : 0;
        return new AiStatusResponse(Options.HasApiKey, user.AiConsentAt is not null, user.AiConsentAt, Options.DailyLimitPerUser, usedToday);
    }

    public async Task<AiConsentResponse> GetConsentAsync(CancellationToken cancellationToken)
    {
        var user = await LoadUserAsync(cancellationToken);
        return new AiConsentResponse(user.AiConsentAt is not null, user.AiConsentAt);
    }

    // 동의 켜기/끄기. 이미 켜져 있으면 처음 동의한 시각을 그대로 둔다.
    // 끄면 저장된 AI 분석을 모두 지운다 (개인정보 최소화: 동의를 거두면 AI가 만든 결과도 남기지 않는다)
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
            // 사용자 행을 먼저 UPDATE한다 → 이 행이 트랜잭션 끝까지 잠긴다. 분석 저장(SaveAsync)도 같은 행을 잠그고 동의를 확인하므로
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

    // 저장된 분석. 없으면 404
    public async Task<ServiceResult<AiReportResponse>> GetReportAsync(int year, int month, CancellationToken cancellationToken)
    {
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

    // 분석 만들기(또는 다시 만들기). 검사 순서: 달 → 키 설정 → 동의 → 진행 중 → 하루 횟수 → AI 호출 → 답 검사 → 저장
    public async Task<AiOutcome<AiReportResponse>> GenerateAsync(int year, int month, CancellationToken cancellationToken)
    {
        if (ValidateMonth<AiReportResponse>(year, month) is { } error) return error;
        if (!Options.HasApiKey)
            return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status503ServiceUnavailable, "not_configured", "AI 분석이 설정되지 않았습니다.");

        var userId = UserId;
        if (!await HasConsentAsync(userId, cancellationToken))
            return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status403Forbidden, "consent_required", ConsentRequiredMessage);

        if (!gate.TryEnter(userId))
            return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status409Conflict, "in_progress", "AI 분석을 만드는 중입니다. 잠시 후 다시 확인하세요.");
        try
        {
            if (!await TryUseDailyQuotaAsync(userId, cancellationToken))
                return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status429TooManyRequests, "daily_limit",
                    $"AI 분석은 하루 {Options.DailyLimitPerUser}번까지 만들 수 있습니다. 내일 다시 시도하세요.");

            // 여기부터는 요청의 cancellationToken 대신 별도 제한 시간을 쓴다.
            // 사용자가 기다리다 화면을 떠나도(요청 취소) AI 비용은 이미 들었으므로, 끝까지 받아서 저장해 두면 다시 열었을 때 볼 수 있다
            using var timeout = new CancellationTokenSource(GenerateTimeout);
            AiCompletion completion;
            try
            {
                var input = await inputBuilder.BuildAsync(year, month, timeout.Token);
                // 보내기 직전에 동의를 한 번 더 확인한다 (처음 확인한 뒤 다른 탭에서 동의를 껐을 수 있다)
                if (!await HasConsentAsync(userId, timeout.Token))
                    return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status403Forbidden, "consent_required", ConsentRequiredMessage);
                completion = await aiClient.CompleteAsync(AiReportParser.SystemPrompt, AiInputBuilder.ToJson(input), AiReportParser.Schema, timeout.Token);
            }
            catch (AiClientException ex)
            {
                return ex.Failure switch
                {
                    AiClientFailure.Busy => AiOutcome<AiReportResponse>.Fail(StatusCodes.Status503ServiceUnavailable, "ai_busy",
                        "AI 서비스가 바쁩니다. 잠시 후 다시 시도하세요."),
                    // 키·결제·권한 문제: 사용자가 고칠 수 없으니 관리자에게 알리도록 안내. 키 값은 어디에도 쓰지 않는다
                    AiClientFailure.Unauthorized => AiOutcome<AiReportResponse>.Fail(StatusCodes.Status502BadGateway, "ai_config_error",
                        "AI 분석 설정에 문제가 있습니다. 관리자에게 알려 주세요."),
                    AiClientFailure.Timeout => AiOutcome<AiReportResponse>.Fail(StatusCodes.Status504GatewayTimeout, "ai_timeout", TimeoutMessage),
                    _ => AiOutcome<AiReportResponse>.Fail(StatusCodes.Status502BadGateway, "ai_failed",
                        "AI 분석을 만들지 못했습니다. 잠시 후 다시 시도하세요."),
                };
            }
            // 위의 10분 제한 시간이 지난 경우 (입력 만들기·SDK 재시도가 길어질 때)
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status504GatewayTimeout, "ai_timeout", TimeoutMessage);
            }

            // 거절: 분류만 로그에 남긴다 (데이터·설명 문장은 남기지 않는다)
            if (completion.StopReason == "refusal")
            {
                logger.LogWarning("AI 분석 거절: {Category}", completion.RefusalCategory ?? "(none)");
                return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status502BadGateway, "ai_refused", "AI가 이번 분석을 만들지 못했습니다.");
            }
            // 길이 초과로 잘린 답은 JSON이 깨져 있으므로 다시 시도하지 않고 실패로 처리한다 (재시도하면 비용만 두 배)
            if (completion.StopReason == "max_tokens")
            {
                logger.LogWarning("AI 분석이 최대 길이에서 잘림 (output {OutputTokens} tokens)", completion.OutputTokens);
                return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status502BadGateway, "ai_failed", "AI 분석을 만들지 못했습니다. 잠시 후 다시 시도하세요.");
            }

            var content = AiReportParser.Parse(completion.Text);
            if (content is null)
            {
                // 답 내용은 로그에 남기지 않는다 (금액 등이 들어 있을 수 있다). 길이만
                logger.LogWarning("AI 분석 답의 형식이 맞지 않음 (length {Length})", completion.Text.Length);
                return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status502BadGateway, "ai_invalid", "AI 분석 결과를 읽지 못했습니다. 다시 시도하세요.");
            }

            // 저장은 제한 시간·요청 취소와 상관없이 끝낸다 (CancellationToken.None) — 이미 비용을 낸 결과를 잃지 않게
            var report = await SaveAsync(userId, year, month, content, completion, CancellationToken.None);
            if (report is null)
                return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status403Forbidden, "consent_required", ConsentRequiredMessage);
            return AiOutcome<AiReportResponse>.Ok(ToResponse(report));
        }
        finally
        {
            // try 안에서 return해도 finally는 항상 실행된다 → 문이 열린 채로 남지 않는다
            gate.Exit(userId);
        }
    }

    // ---- 내부 도우미 ----

    // 같은 달이 있으면 덮어쓰고(다시 분석), 없으면 새로 만든다 (upsert, DashboardLayoutService와 같은 방식).
    // AI를 기다리는 사이 동의를 껐으면 저장하지 않고 null을 돌려준다.
    // 동의 확인과 저장 사이에 해제가 끼어들지 않게, 트랜잭션 안에서 사용자 행을 잠그고(FOR UPDATE) 확인한다 (SetConsentAsync 설명 참고)
    private async Task<AiMonthlyReport?> SaveAsync(
        string userId, int year, int month, AiReportContent content, AiCompletion completion, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // SqlQuery<T>: 직접 쓴 SQL의 결과를 받는다. 결과 열 이름을 "Value"로 맞추면 값 하나짜리 목록이 된다.
        // {userId}는 글자로 붙지 않고 SQL 매개변수로 전달된다 (SQL injection 방지).
        // FOR UPDATE: 이 행을 트랜잭션이 끝날 때까지 잠근다 → 동의 해제 UPDATE는 우리가 끝날 때까지 기다린다.
        // ToListAsync로 그대로 실행한다 (FirstAsync처럼 EF가 SQL을 감싸면 FOR UPDATE가 바깥에 붙지 않는다)
        var consent = await db.Database
            .SqlQuery<DateTime?>($"""SELECT "AiConsentAt" AS "Value" FROM "AspNetUsers" WHERE "Id" = {userId} FOR UPDATE""")
            .ToListAsync(cancellationToken);
        if (consent is not [not null]) return null; // 목록 패턴: 정확히 1개이고 그 값이 null이 아닐 때만 통과

        var report = await db.AiMonthlyReports.SingleOrDefaultAsync(r => r.Year == year && r.Month == month, cancellationToken);
        if (report is null)
        {
            report = new AiMonthlyReport { UserId = userId, Year = year, Month = month };
            db.AiMonthlyReports.Add(report);
        }
        report.ResultJson = JsonSerializer.Serialize(content, JsonOptions);
        report.Model = completion.Model.Length <= 64 ? completion.Model : completion.Model[..64];
        report.InputTokens = completion.InputTokens;
        report.OutputTokens = completion.OutputTokens;
        report.CreatedAt = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return report;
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

    // 분석할 수 있는 달인지: 1~12월, 2000~2100년, 이번 달까지 (아직 오지 않은 달은 데이터가 없다)
    private AiOutcome<T>? ValidateMonth<T>(int year, int month)
    {
        if (year < 2000 || year > 2100)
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

    private static AiReportResponse ToResponse(AiMonthlyReport report) => new(
        report.Year,
        report.Month,
        JsonSerializer.Deserialize<AiReportContent>(report.ResultJson, JsonOptions)!,
        report.Model,
        report.CreatedAt);
}

// AI 작업 결과: 성공(값) / 입력칸 오류(400) / 그 밖의 실패(상태 코드 + 구분 코드 + 문구).
// ServiceResult(404·400·409)로는 403·429·502·503 같은 경우를 나타낼 수 없어서 AI 기능 전용으로 둔다.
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
