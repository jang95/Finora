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

    // AI 호출 + 저장 전체의 제한 시간. SDK의 한 번 시도 제한(90초)과 재시도를 합친 것보다 넉넉하게 둔다
    private static readonly TimeSpan GenerateTimeout = TimeSpan.FromMinutes(5);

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
            await db.Users.Where(u => u.Id == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.AiConsentAt, u => u.AiConsentAt ?? now), cancellationToken);
        }
        else
        {
            // 트랜잭션: 두 작업(분석 삭제 + 동의 해제)을 한 묶음으로. 중간에 실패하면 둘 다 없던 일이 된다
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // ExecuteDeleteAsync: DELETE 문 하나. Global Query Filter가 붙어서 내 분석만 지운다
            await db.AiMonthlyReports.ExecuteDeleteAsync(cancellationToken);
            await db.Users.Where(u => u.Id == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.AiConsentAt, (DateTime?)null), cancellationToken);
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
        var user = await LoadUserAsync(cancellationToken);
        if (user.AiConsentAt is null)
            return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status403Forbidden, "consent_required", "설정에서 AI 분석 사용에 동의해야 합니다.");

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
            var input = await inputBuilder.BuildAsync(year, month, timeout.Token);

            AiCompletion completion;
            try
            {
                completion = await aiClient.CompleteAsync(AiReportParser.SystemPrompt, AiInputBuilder.ToJson(input), AiReportParser.Schema, timeout.Token);
            }
            catch (AiClientException ex)
            {
                return ex.Failure switch
                {
                    AiClientFailure.Busy => AiOutcome<AiReportResponse>.Fail(StatusCodes.Status503ServiceUnavailable, "ai_busy",
                        "AI 서비스가 바쁩니다. 잠시 후 다시 시도하세요."),
                    // 키가 틀린 경우: 사용자가 고칠 수 없으니 관리자에게 알리도록 안내. 키 값은 어디에도 쓰지 않는다
                    AiClientFailure.Unauthorized => AiOutcome<AiReportResponse>.Fail(StatusCodes.Status502BadGateway, "ai_config_error",
                        "AI 분석 설정에 문제가 있습니다. 관리자에게 알려 주세요."),
                    AiClientFailure.Timeout => AiOutcome<AiReportResponse>.Fail(StatusCodes.Status504GatewayTimeout, "ai_timeout",
                        "AI 응답이 너무 오래 걸립니다. 잠시 후 다시 시도하세요."),
                    _ => AiOutcome<AiReportResponse>.Fail(StatusCodes.Status502BadGateway, "ai_failed",
                        "AI 분석을 만들지 못했습니다. 잠시 후 다시 시도하세요."),
                };
            }
            // 위의 5분 제한 시간이 지난 경우 (SDK 재시도가 길어질 때)
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                return AiOutcome<AiReportResponse>.Fail(StatusCodes.Status504GatewayTimeout, "ai_timeout", "AI 응답이 너무 오래 걸립니다. 잠시 후 다시 시도하세요.");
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

            var report = await SaveAsync(userId, year, month, content, completion, timeout.Token);
            return AiOutcome<AiReportResponse>.Ok(ToResponse(report));
        }
        finally
        {
            // try 안에서 return해도 finally는 항상 실행된다 → 문이 열린 채로 남지 않는다
            gate.Exit(userId);
        }
    }

    // ---- 내부 도우미 ----

    // 같은 달이 있으면 덮어쓰고(다시 분석), 없으면 새로 만든다 (upsert, DashboardLayoutService와 같은 방식)
    private async Task<AiMonthlyReport> SaveAsync(
        string userId, int year, int month, AiReportContent content, AiCompletion completion, CancellationToken cancellationToken)
    {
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
        return report;
    }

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
                .SetProperty(u => u.AiRequestDate, today), cancellationToken);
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
