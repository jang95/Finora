using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Finora.Api.Auth;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Finora.Api.Services;
using Finora.Api.Services.Ai;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace Finora.Api.Tests;

// AI 월간 분석 API (결정 D38, D39). 실제 Ollama·Claude API는 부르지 않는다 — FakeAiAnalysisClient가 정해 둔 답을 돌려준다.
// 결정 D39부터 POST는 202로 바로 끝나고 분석은 뒤에서(AiGenerationWorker) 만들어진다 → 테스트는 GET으로 상태가 바뀔 때까지 확인한다
public class AiApiTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    // xUnit은 테스트마다 이 클래스를 새로 만든다 → 테스트마다 새 가짜 클라이언트
    private readonly FakeAiAnalysisClient _fake = new();

    // AI가 "설정된" 서버 (가짜 주소 + 가짜 클라이언트). dailyLimit: 하루 횟수 제한
    private WebApplicationFactory<Program> Server(int dailyLimit = 10) => factory.WithWebHostBuilder(b => b
        .UseSetting("Auth:LoginPermitPerMinute", "1000")
        .UseSetting("Ai:DailyLimitPerUser", dailyLimit.ToString())
        .WithAiFake(_fake));

    private const string Report = "/api/ai/reports/2026/11";

    [Fact]
    public async Task Status_WithoutSettings_ReportsNotConfigured_AndGenerateReturns503()
    {
        // 기본 서버는 Ollama 주소·키가 빈 값 (DisableAi)
        var server = factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000"));
        var client = await server.RegisterAndLoginAsync();
        await ConsentAsync(client, true);

        var status = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.False(status.GetProperty("configured").GetBoolean());
        Assert.True(status.GetProperty("consented").GetBoolean());
        Assert.Equal("local", status.GetProperty("provider").GetString());

        var response = await client.PostAsync(Report, null);
        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "not_configured");
    }

    // 공급자별 "설정됨": local은 Ollama 주소, anthropic은 키 (상태만 보고 AI는 부르지 않는다)
    [Fact]
    public async Task Status_ReportsProviderAndConfiguredPerProvider()
    {
        var local = await Server().RegisterAndLoginAsync();
        var localStatus = await local.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.True(localStatus.GetProperty("configured").GetBoolean());
        Assert.Equal("local", localStatus.GetProperty("provider").GetString());

        var anthropicNoKey = await factory.WithWebHostBuilder(b => b
            .UseSetting("Auth:LoginPermitPerMinute", "1000")
            .WithAiFake(_fake)
            .UseSetting("Ai:Provider", "Anthropic")).RegisterAndLoginAsync();
        var noKeyStatus = await anthropicNoKey.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.False(noKeyStatus.GetProperty("configured").GetBoolean());
        Assert.Equal("anthropic", noKeyStatus.GetProperty("provider").GetString());

        var anthropic = await factory.WithWebHostBuilder(b => b
            .UseSetting("Auth:LoginPermitPerMinute", "1000")
            .WithAiFake(_fake)
            .UseSetting("Ai:Provider", "Anthropic")
            .UseSetting("Ai:AnthropicApiKey", "test-key-not-real")).RegisterAndLoginAsync();
        var keyStatus = await anthropic.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.True(keyStatus.GetProperty("configured").GetBoolean());
        Assert.Equal("anthropic", keyStatus.GetProperty("provider").GetString());
    }

    [Fact]
    public async Task Generate_WithoutConsent_Returns403_AndSendsNothing()
    {
        var client = await Server().RegisterAndLoginAsync();

        var response = await client.PostAsync(Report, null);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "consent_required");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Report)).StatusCode);
        Assert.Empty(_fake.UserContents);
    }

    [Fact]
    public async Task Generate_FutureOrInvalidMonth_Returns400()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        var next = KoreaTime.Today(TimeProvider.System).AddMonths(1);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/ai/reports/{next.Year}/{next.Month}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/ai/reports/2026/13", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/ai/reports/{next.Year}/{next.Month}/preview")).StatusCode);
        Assert.Empty(_fake.UserContents);
    }

    [Fact]
    public async Task Generate_Returns202Generating_ThenCompletes()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Report)).StatusCode);

        var accepted = await RequestAsync(client, Report);
        Assert.Equal("generating", accepted.GetProperty("status").GetString());
        // 아직 성공한 분석이 없다: null이 빠지지 않고 "null"로 온다 (화면 타입과 같게)
        Assert.Equal(JsonValueKind.Null, accepted.GetProperty("report").ValueKind);
        Assert.Equal(JsonValueKind.Null, accepted.GetProperty("model").ValueKind);
        Assert.Equal(JsonValueKind.Null, accepted.GetProperty("errorCode").ValueKind);
        Assert.NotEqual(default, accepted.GetProperty("requestedAt").GetDateTime());

        var report = await WaitDoneAsync(client, Report);
        Assert.Equal("completed", report.GetProperty("status").GetString());
        Assert.Equal(2026, report.GetProperty("year").GetInt32());
        Assert.Equal(11, report.GetProperty("month").GetInt32());
        Assert.Equal("claude-opus-5-5", report.GetProperty("model").GetString());
        Assert.NotEqual(JsonValueKind.Null, report.GetProperty("createdAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, report.GetProperty("errorMessage").ValueKind);
        Assert.Equal("이번 달 요약입니다.", report.GetProperty("report").GetProperty("summary").GetString());
        Assert.Equal("식비", report.GetProperty("report").GetProperty("spending")[0].GetProperty("category").GetString());
    }

    [Fact]
    public async Task Generate_Twice_OverwritesSameMonth()
    {
        var server = Server();
        var client = await server.RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        await RequestAsync(client, Report);
        await WaitDoneAsync(client, Report);

        _fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("다시 만든 요약"));
        await RequestAsync(client, Report);

        var report = await WaitDoneAsync(client, Report);
        Assert.Equal("다시 만든 요약", report.GetProperty("report").GetProperty("summary").GetString());
        await using var db = server.CreateDb();
        var userId = await UserIdOfAsync(client, db);
        Assert.Equal(1, await db.AiMonthlyReports.IgnoreQueryFilters().CountAsync(r => r.UserId == userId));
    }

    [Fact]
    public async Task Generate_OverDailyLimit_Returns429()
    {
        var client = await Server(dailyLimit: 2).RegisterAndLoginAsync();
        await ConsentAsync(client, true);

        await RequestAsync(client, Report);
        await WaitDoneAsync(client, Report);
        await RequestAsync(client, "/api/ai/reports/2026/10");
        await WaitDoneAsync(client, "/api/ai/reports/2026/10");
        var third = await client.PostAsync(Report, null);

        await AssertProblemAsync(third, HttpStatusCode.TooManyRequests, "daily_limit");
        Assert.Equal(2, _fake.UserContents.Count);
        // 거절된 요청은 이미 끝난 분석의 상태를 바꾸지 않는다
        Assert.Equal("completed", (await GetReportAsync(client, Report)).GetProperty("status").GetString());
        var status = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.Equal(2, status.GetProperty("usedToday").GetInt32());
        Assert.Equal(2, status.GetProperty("dailyLimit").GetInt32());
    }

    // 만드는 중이면 같은 달·다른 달 모두 409 (작업자는 하나씩 처리하므로 한 사람이 줄을 길게 세우지 않는다)
    [Fact]
    public async Task Generate_WhileGenerating_Returns409_ForAnyMonth()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await RequestAsync(client, Report);
        await _fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.Conflict, "in_progress");
        await AssertProblemAsync(await client.PostAsync("/api/ai/reports/2026/10", null), HttpStatusCode.Conflict, "in_progress");
        Assert.Equal("generating", (await GetReportAsync(client, Report)).GetProperty("status").GetString());
        // 상태 API가 지금 만들어지는 달을 알려 준다 (다른 달 화면에서도 버튼을 막는 데 쓴다)
        var busy = (await client.GetFromJsonAsync<JsonElement>("/api/ai/status")).GetProperty("generating");
        Assert.Equal(2026, busy.GetProperty("year").GetInt32());
        Assert.Equal(11, busy.GetProperty("month").GetInt32());
        _fake.Hold.SetResult();

        Assert.Equal("completed", (await WaitDoneAsync(client, Report)).GetProperty("status").GetString());
        // 끝나면 null (빠지지 않고 "null"로 온다)
        var idle = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.Equal(JsonValueKind.Null, idle.GetProperty("generating").ValueKind);
        // 409는 하루 횟수를 쓰지 않는다
        var status = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.Equal(1, status.GetProperty("usedToday").GetInt32());
        // 끝난 뒤에는 다시 요청할 수 있다
        await RequestAsync(client, "/api/ai/reports/2026/10");
        await WaitDoneAsync(client, "/api/ai/reports/2026/10");
    }

    [Fact]
    public async Task InvalidAiJson_Fails_AndKeepsPreviousSuccess()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Respond = () => FakeAiAnalysisClient.Completion("{\"summary\": 123}");

        await RequestAsync(client, Report);
        var failed = await WaitDoneAsync(client, Report);
        AssertFailed(failed, "ai_invalid");
        Assert.Equal(JsonValueKind.Null, failed.GetProperty("report").ValueKind);

        _fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("이전 분석"));
        await RequestAsync(client, Report);
        Assert.Equal("completed", (await WaitDoneAsync(client, Report)).GetProperty("status").GetString());

        // 다시 분석이 실패해도 이전 성공 결과는 남는다 (status는 failed, report는 이전 것)
        _fake.Respond = () => FakeAiAnalysisClient.Completion("JSON이 아닌 문장");
        var again = await RequestAsync(client, Report);
        Assert.Equal("이전 분석", again.GetProperty("report").GetProperty("summary").GetString());
        var kept = await WaitDoneAsync(client, Report);
        AssertFailed(kept, "ai_invalid");
        Assert.Equal("이전 분석", kept.GetProperty("report").GetProperty("summary").GetString());
        Assert.Equal("claude-opus-5-5", kept.GetProperty("model").GetString());
    }

    [Fact]
    public async Task Refusal_Fails_AndKeepsPreviousReport()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        await RequestAsync(client, Report);
        await WaitDoneAsync(client, Report);

        _fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("거절인데 온 글"), "refusal", "cyber");
        await RequestAsync(client, Report);

        var report = await WaitDoneAsync(client, Report);
        AssertFailed(report, "ai_refused");
        Assert.Equal("이번 달 요약입니다.", report.GetProperty("report").GetProperty("summary").GetString());
    }

    [Fact]
    public async Task MaxTokens_FailsWithAiFailed()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Respond = () => FakeAiAnalysisClient.Completion("{\"summary\": \"잘린", "max_tokens");

        await RequestAsync(client, Report);
        AssertFailed(await WaitDoneAsync(client, Report), "ai_failed");
    }

    // AI 호출 실패 종류 → 실패 코드 (화면은 errorMessage를 그대로 보여 준다)
    [Theory]
    [InlineData(AiClientFailure.Busy, "ai_busy")]
    [InlineData(AiClientFailure.Unauthorized, "ai_config_error")]
    [InlineData(AiClientFailure.Timeout, "ai_timeout")]
    [InlineData(AiClientFailure.Unavailable, "ai_failed")]
    [InlineData(AiClientFailure.Unreachable, "ai_unavailable")]
    public async Task ClientFailure_MapsToErrorCode(AiClientFailure failure, string code)
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Respond = () => throw new AiClientException(failure, "fake");

        await RequestAsync(client, Report);
        AssertFailed(await WaitDoneAsync(client, Report), code);
    }

    // 요약에 입력에 없는 금액이 있으면 분석 전체가 실패한다 (AiNumberVerifier)
    [Fact]
    public async Task UnverifiableSummaryNumber_FailsWithAiUnverified()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("이번 달 식비가 500만 원이나 나왔어요."));

        await RequestAsync(client, Report);
        var report = await WaitDoneAsync(client, Report);
        AssertFailed(report, "ai_unverified");
        Assert.Equal(JsonValueKind.Null, report.GetProperty("report").ValueKind);
        // 로컬 모델(Ollama)이라 같은 작업 안에서 한 번 더 만들어 봤다. 하루 횟수는 1번
        Assert.Equal(2, _fake.UserContents.Count);
        Assert.Equal(1, (await client.GetFromJsonAsync<JsonElement>("/api/ai/status")).GetProperty("usedToday").GetInt32());
    }

    // 요약 숫자 검사에 떨어져도 두 번째 시도가 맞으면 성공한다 (Ollama만)
    [Fact]
    public async Task UnverifiableSummary_RetriedOnce_ThenSucceeds()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        var calls = 0;
        _fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson(
            Interlocked.Increment(ref calls) == 1 ? "저축이 500만 원 늘었어요." : "이번 달 요약입니다."));

        await RequestAsync(client, Report);
        var report = await WaitDoneAsync(client, Report);
        Assert.Equal("completed", report.GetProperty("status").GetString());
        Assert.Equal("이번 달 요약입니다.", report.GetProperty("report").GetProperty("summary").GetString());
        Assert.Equal(2, calls);
        Assert.Equal(1, (await client.GetFromJsonAsync<JsonElement>("/api/ai/status")).GetProperty("usedToday").GetInt32());
    }

    // Claude(Anthropic)는 요청마다 비용이 들어 다시 시도하지 않는다
    [Fact]
    public async Task UnverifiableSummary_NotRetried_ForAnthropic()
    {
        var server = factory.WithWebHostBuilder(b => b
            .UseSetting("Auth:LoginPermitPerMinute", "1000")
            .WithAiFake(_fake)
            .UseSetting("Ai:Provider", "Anthropic")
            .UseSetting("Ai:AnthropicApiKey", "test-key-not-real"));
        var client = await server.RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("저축이 500만 원 늘었어요."));

        await RequestAsync(client, Report);
        AssertFailed(await WaitDoneAsync(client, Report), "ai_unverified");
        Assert.Single(_fake.UserContents);
    }

    // AI 서버에 연결조차 못 했으면(ai_unavailable) 하루 횟수를 돌려준다. 다른 실패는 그대로 센다 (FailedAttempt_StillCountsTowardDailyLimit)
    [Fact]
    public async Task Unavailable_GivesDailyUseBack()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Respond = () => throw new AiClientException(AiClientFailure.Unreachable, "down");

        await RequestAsync(client, Report);
        AssertFailed(await WaitDoneAsync(client, Report), "ai_unavailable");

        var status = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.Equal(0, status.GetProperty("usedToday").GetInt32());
    }

    // 작업이 사라진 "generating"(대기열에도 없고 제한 시간 + 5분이 지남)은 조회·요청 때 시간 초과 실패로 바뀌어 사용자가 막히지 않는다
    [Fact]
    public async Task OrphanedGenerating_ExpiresAfterTimeout()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 21, 3, 0, 0, TimeSpan.Zero));
        var server = ClockServer(clock);
        var client = await server.RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        // 작업 없이 "generating" 행만 있는 상태 (작업이 사라진 경우를 흉내 낸다)
        await using (var db = server.CreateDb())
        {
            db.AiMonthlyReports.Add(new AiMonthlyReport
            {
                UserId = await UserIdOfAsync(client, db), Year = 2026, Month = 11,
                Status = AiReportStatus.Generating, RequestedAt = clock.UtcNow.UtcDateTime,
            });
            await db.SaveChangesAsync();
        }
        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.Conflict, "in_progress");

        clock.UtcNow = clock.UtcNow.AddMinutes(21); // 기본 제한 시간 15분 + 5분 넘김
        var status = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.Equal(JsonValueKind.Null, status.GetProperty("generating").ValueKind);
        AssertFailed(await GetReportAsync(client, Report), "ai_timeout");

        // 다시 요청할 수 있다 (409가 아니다)
        await RequestAsync(client, Report);
        Assert.Equal("completed", (await WaitDoneAsync(client, Report)).GetProperty("status").GetString());
    }

    // 다른 사용자 작업 뒤에서 오래 기다리는(또는 처리 중인) 작업은 제한 시간 + 5분이 지나도 시간 초과로 처리하지 않는다
    [Fact]
    public async Task QueuedOrRunningJob_IsNotExpired()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 21, 3, 0, 0, TimeSpan.Zero));
        var server = ClockServer(clock);
        var alice = await server.RegisterAndLoginAsync();
        var bob = await server.RegisterAndLoginAsync();
        await ConsentAsync(alice, true);
        await ConsentAsync(bob, true);
        _fake.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await RequestAsync(alice, Report);                         // 처리 중 (AI 답을 기다림)
        await _fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await RequestAsync(bob, Report);                           // Alice 뒤에서 대기 중

        clock.UtcNow = clock.UtcNow.AddMinutes(30);
        Assert.Equal("generating", (await GetReportAsync(bob, Report)).GetProperty("status").GetString());
        Assert.Equal("generating", (await GetReportAsync(alice, Report)).GetProperty("status").GetString());
        Assert.Equal(11, (await bob.GetFromJsonAsync<JsonElement>("/api/ai/status")).GetProperty("generating").GetProperty("month").GetInt32());
        await AssertProblemAsync(await bob.PostAsync("/api/ai/reports/2026/10", null), HttpStatusCode.Conflict, "in_progress");

        _fake.Hold.SetResult();
        Assert.Equal("completed", (await WaitDoneAsync(alice, Report)).GetProperty("status").GetString());
        Assert.Equal("completed", (await WaitDoneAsync(bob, Report)).GetProperty("status").GetString());
    }

    private WebApplicationFactory<Program> ClockServer(FixedClock clock) => factory.WithWebHostBuilder(b => b
        .UseSetting("Auth:LoginPermitPerMinute", "1000")
        .WithAiFake(_fake)
        .ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock)));

    // 동의 끄기 → 켜기 → 다시 요청을 첫 작업이 도는 사이에 하면, 첫 작업은 새 행을 덮어쓰지 않는다
    [Fact]
    public async Task ConsentOffOnAndRerequest_WhileRunning_OldJobDoesNotOverwrite()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        var calls = 0;
        _fake.Respond = () => Interlocked.Increment(ref calls) == 1
            ? FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("지난 작업"))
            : FakeAiAnalysisClient.Completion("{\"summary\": 123}");
        _fake.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await RequestAsync(client, Report);
        await _fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await ConsentAsync(client, false);
        await ConsentAsync(client, true);
        await RequestAsync(client, Report);
        _fake.Hold.SetResult();

        var report = await WaitDoneAsync(client, Report);
        AssertFailed(report, "ai_invalid");
        Assert.Equal(JsonValueKind.Null, report.GetProperty("report").ValueKind);
        Assert.Equal(2, calls);
    }

    // 항목(눈에 띄는 점 등)의 숫자가 틀리면 그 항목만 빠지고 나머지는 저장된다
    [Fact]
    public async Task UnverifiableItemNumber_DropsOnlyThatItem()
    {
        var client = await Server().RegisterAndLoginAsync();
        var categories = await client.GetFromJsonAsync<List<JsonElement>>("/api/categories");
        var food = categories!.Single(c => c.GetProperty("name").GetString() == "식비").GetProperty("id").GetInt32();
        await CreateIdAsync(client, "/api/transactions", new { date = "2026-11-03", type = "Expense", categoryId = food, amount = 312000 });
        await ConsentAsync(client, true);
        _fake.Respond = () => FakeAiAnalysisClient.Completion(JsonSerializer.Serialize(new
        {
            summary = "이번 달 지출은 312,000원이에요.",
            highlights = new[]
            {
                new { title = "식비", detail = "식비로 약 31만 원을 썼어요." },
                new { title = "지어낸 숫자", detail = "저축이 500만 원 늘었어요." },
            },
            spending = new[] { new { category = "식비", comment = "지출의 100%가 식비예요." } },
            suggestions = new[] { "월 30만 원 이하로 줄여 보세요.", "고정 지출을 점검해 보세요." },
        }));

        await RequestAsync(client, Report);
        var report = (await WaitDoneAsync(client, Report)).GetProperty("report");

        var highlight = Assert.Single(report.GetProperty("highlights").EnumerateArray());
        Assert.Equal("식비", highlight.GetProperty("title").GetString());
        Assert.Single(report.GetProperty("spending").EnumerateArray());
        var suggestion = Assert.Single(report.GetProperty("suggestions").EnumerateArray());
        Assert.Equal("고정 지출을 점검해 보세요.", suggestion.GetString());
    }

    [Fact]
    public async Task RevokeConsent_DeletesAllReports()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        await RequestAsync(client, Report);
        await WaitDoneAsync(client, Report);
        await RequestAsync(client, "/api/ai/reports/2026/10");
        await WaitDoneAsync(client, "/api/ai/reports/2026/10");

        var revoked = await ConsentAsync(client, false);
        Assert.False(revoked.GetProperty("enabled").GetBoolean());
        Assert.False(revoked.TryGetProperty("consentedAt", out _)); // null은 JSON에서 빠진다

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Report)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/ai/reports/2026/10")).StatusCode);
        // 다시 만들려면 다시 동의해야 한다
        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.Forbidden, "consent_required");
    }

    [Fact]
    public async Task Consent_KeepsFirstConsentTime_AndRequiresValue()
    {
        var client = await Server().RegisterAndLoginAsync();
        var first = await ConsentAsync(client, true);
        var second = await ConsentAsync(client, true);

        Assert.True(second.GetProperty("enabled").GetBoolean());
        Assert.Equal(first.GetProperty("consentedAt").GetDateTime(), second.GetProperty("consentedAt").GetDateTime());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/ai/consent", new { })).StatusCode);
    }

    // 개인정보 최소화 (사용자 결정): 메모·계좌 이름·종목 이름·저금 이름·금융기관 이름은 AI 입력에 없다.
    // 특이한 가짜 문자열을 넣고, 미리보기와 실제로 보낸 입력 모두에 그 글자가 없는지 확인한다
    [Fact]
    public async Task Input_ContainsAggregatesOnly_NoMemosOrNames()
    {
        var client = await Server().RegisterAndLoginAsync();
        var categories = await client.GetFromJsonAsync<List<JsonElement>>("/api/categories");
        int CategoryId(string name) => categories!.Single(c => c.GetProperty("name").GetString() == name).GetProperty("id").GetInt32();

        var bank = await CreateIdAsync(client, "/api/accounts", new { name = "비밀통장QX7", type = "Bank", openingBalance = 1000000, openingDate = "2026-01-01" });
        var brokerage = await CreateIdAsync(client, "/api/accounts", new { name = "비밀증권QX8", type = "Brokerage", openingBalance = 0, openingDate = "2026-01-01" });
        await CreateIdAsync(client, "/api/transactions", new { date = "2026-11-03", type = "Expense", categoryId = CategoryId("식비"), amount = 12000, memo = "비밀메모QX1", accountId = bank });
        await CreateIdAsync(client, "/api/transactions", new { date = "2026-11-05", type = "Income", categoryId = CategoryId("급여"), amount = 3000000, memo = "비밀월급QX2" });
        await CreateIdAsync(client, "/api/transactions", new { date = "2026-10-05", type = "Expense", categoryId = CategoryId("식비"), amount = 50000, memo = "비밀지난달QX3" });
        var saving = await CreateIdAsync(client, "/api/savings", new { name = "비밀저금QX4", kind = "Free", startDate = "2026-01-01", bankName = "비밀은행QX5", memo = "비밀저금메모QX9" });
        await CreateIdAsync(client, $"/api/savings/{saving}/entries", new { date = "2026-11-10", type = "Deposit", amount = 200000, memo = "비밀입금QXA" });
        var stock = await CreateIdAsync(client, "/api/stocks", new { accountId = brokerage, name = "비밀종목QX6", symbol = "999999", currentPrice = 11000 });
        await CreateIdAsync(client, $"/api/stocks/{stock}/trades", new { type = "Buy", date = "2026-11-12", quantity = 10, price = 10000, memo = "비밀매수QXB" });
        await ConsentAsync(client, true);

        var preview = await client.GetStringAsync($"{Report}/preview");
        await RequestAsync(client, Report);
        await WaitDoneAsync(client, Report);
        var sent = Assert.Single(_fake.UserContents);

        // 미리보기와 실제로 보낸 입력이 글자 하나까지 같다 (뒤 작업자가 만든 입력도 요청 때와 같다)
        Assert.Equal(preview, sent);
        Assert.DoesNotContain("QX", sent);
        Assert.DoesNotContain("999999", sent);

        // 집계값은 들어 있다: 11월 수입·지출·저금, 대분류 이름, 수익률
        using var json = JsonDocument.Parse(sent);
        var root = json.RootElement;
        Assert.Equal("2026-11", root.GetProperty("targetMonth").GetString());
        var months = root.GetProperty("months");
        Assert.Equal(6, months.GetArrayLength());
        var november = months[5];
        Assert.Equal("2026-11", november.GetProperty("month").GetString());
        Assert.Equal(3000000m, november.GetProperty("income").GetDecimal());
        Assert.Equal(12000m, november.GetProperty("expense").GetDecimal());
        Assert.Equal(200000m, november.GetProperty("netSaved").GetDecimal());
        Assert.Equal(2788000m, november.GetProperty("remainingAfterSaving").GetDecimal());
        Assert.Equal(2, november.GetProperty("transactionCount").GetInt32());
        Assert.Equal("식비", root.GetProperty("categories").GetProperty("targetMonth")[0].GetProperty("category").GetString());
        Assert.Equal(50000m, root.GetProperty("categories").GetProperty("previousMonth")[0].GetProperty("amount").GetDecimal());
        // 투자 화면 합계(GET /api/stocks/summary)와 같은 수익률 하나만
        var stockSummary = await client.GetFromJsonAsync<JsonElement>("/api/stocks/summary");
        Assert.Equal(stockSummary.GetProperty("returnRate").GetDecimal(), root.GetProperty("investment").GetProperty("returnRate").GetDecimal());
        Assert.Equal(7, root.GetProperty("weekdayAverages").GetArrayLength());
        Assert.Equal(2, root.GetProperty("assets").GetArrayLength());
    }

    // AI를 기다리는 사이 동의를 끄면 결과를 저장하지 않는다 (저장 직전 사용자 행을 잠그고 다시 확인).
    // 작업자는 계속 살아 있어서, 다시 동의하면 새 분석을 만들 수 있다
    [Fact]
    public async Task RevokeConsent_WhileGenerating_DoesNotSave()
    {
        var server = Server();
        var client = await server.RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await RequestAsync(client, Report);
        await _fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await ConsentAsync(client, false);
        _fake.Hold.SetResult();

        // 작업이 끝날 때까지(결과를 버릴 때까지) 기다린 뒤에도 행이 없다
        await using (var db = server.CreateDb())
        {
            var userId = await UserIdOfAsync(client, db);
            await Task.Delay(1000);
            Assert.Equal(0, await db.AiMonthlyReports.IgnoreQueryFilters().CountAsync(r => r.UserId == userId));
        }
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Report)).StatusCode);

        _fake.Hold = null;
        await ConsentAsync(client, true);
        await RequestAsync(client, Report);
        Assert.Equal("completed", (await WaitDoneAsync(client, Report)).GetProperty("status").GetString());
    }

    // 하루 횟수는 한국 날짜 기준: 자정(KST)이 지나면 다시 1부터 센다
    [Fact]
    public async Task DailyLimit_ResetsAfterKoreanMidnight()
    {
        // 2026-12-20 23:59 KST (= 14:59 UTC)
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 20, 14, 59, 0, TimeSpan.Zero));
        var server = factory.WithWebHostBuilder(b => b
            .UseSetting("Auth:LoginPermitPerMinute", "1000")
            .UseSetting("Ai:DailyLimitPerUser", "1")
            .WithAiFake(_fake)
            .ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock)));
        var client = await server.RegisterAndLoginAsync();
        await ConsentAsync(client, true);

        await RequestAsync(client, Report);
        await WaitDoneAsync(client, Report);
        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.TooManyRequests, "daily_limit");

        clock.UtcNow = clock.UtcNow.AddMinutes(2); // 2026-12-21 00:01 KST
        var status = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.Equal(0, status.GetProperty("usedToday").GetInt32());
        await RequestAsync(client, Report);
        await WaitDoneAsync(client, Report);
    }

    // 실패한 시도(거절)도 비용이 들 수 있어 하루 횟수에 들어간다
    [Fact]
    public async Task FailedAttempt_StillCountsTowardDailyLimit()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Respond = () => FakeAiAnalysisClient.Completion("", "refusal", "cyber");

        await RequestAsync(client, Report);
        AssertFailed(await WaitDoneAsync(client, Report), "ai_refused");

        var status = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.Equal(1, status.GetProperty("usedToday").GetInt32());
    }

    // 예상하지 못한 예외도 작업자를 죽이지 않는다: 그 작업만 ai_failed가 되고 다음 작업은 정상으로 처리된다
    [Fact]
    public async Task UnexpectedException_MarksFailed_AndWorkerKeepsRunning()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Respond = () => throw new InvalidOperationException("예상하지 못한 오류");
        await RequestAsync(client, Report);
        AssertFailed(await WaitDoneAsync(client, Report), "ai_failed");

        _fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("이번에는 성공"));
        await RequestAsync(client, Report);
        var report = await WaitDoneAsync(client, Report);
        Assert.Equal("completed", report.GetProperty("status").GetString());
        Assert.Equal("이번에는 성공", report.GetProperty("report").GetProperty("summary").GetString());
    }

    // 서버가 꺼질 때 만들던 분석(DB에 generating으로 남음)은 다음 시작 때 server_restarted 실패로 바뀐다
    [Fact]
    public async Task Startup_MarksLeftoverGeneratingRowsAsFailed()
    {
        var server = Server();
        var client = await server.RegisterAndLoginAsync();
        await using (var db = server.CreateDb())
        {
            var userId = await UserIdOfAsync(client, db);
            db.AiMonthlyReports.Add(new AiMonthlyReport
            {
                UserId = userId, Year = 2026, Month = 11, Status = AiReportStatus.Generating, RequestedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        // 새 서버(호스트)를 띄운다 = 서버 재시작
        var restarted = Server();
        _ = restarted.Services;

        var report = await GetReportAsync(client, Report);
        AssertFailed(report, AiGenerationWorker.ServerRestartedCode);
        Assert.Equal(AiGenerationWorker.ServerRestartedMessage, report.GetProperty("errorMessage").GetString());
    }

    // 사용자 분리: 작업자는 요청한 사용자의 데이터만 읽고 그 사용자의 행에만 쓴다 (CurrentUser.UseBackgroundUser)
    [Fact]
    public async Task Worker_UsesOnlyRequestingUsersData()
    {
        var server = Server();
        var alice = await server.RegisterAndLoginAsync();
        var bob = await server.RegisterAndLoginAsync();
        await AddIncomeAsync(alice, 1_111_000);
        await AddIncomeAsync(bob, 2_222_000);
        await ConsentAsync(alice, true);
        await ConsentAsync(bob, true);

        await RequestAsync(alice, Report);
        Assert.Equal("completed", (await WaitDoneAsync(alice, Report)).GetProperty("status").GetString());

        // AI에는 Alice의 숫자만 갔다
        var sent = Assert.Single(_fake.UserContents);
        Assert.Contains("1111000", sent);
        Assert.DoesNotContain("2222000", sent);
        // Bob에게는 아무 행도 생기지 않았다
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync(Report)).StatusCode);
        await using var db = server.CreateDb();
        var bobId = await UserIdOfAsync(bob, db);
        Assert.Equal(0, await db.AiMonthlyReports.IgnoreQueryFilters().CountAsync(r => r.UserId == bobId));

        // Bob의 작업도 Bob의 숫자만 쓴다
        await RequestAsync(bob, Report);
        await WaitDoneAsync(bob, Report);
        Assert.Contains("2222000", _fake.UserContents[1]);
        Assert.DoesNotContain("1111000", _fake.UserContents[1]);
    }

    // 뒤 작업 scope에서 정한 사용자로 Global Query Filter가 걸린다. 웹 요청 안에서는 사용자를 바꿀 수 없다
    [Fact]
    public async Task BackgroundUserScope_SeesOnlyThatUser()
    {
        var server = Server();
        var alice = await server.RegisterAndLoginAsync();
        var bob = await server.RegisterAndLoginAsync();
        await AddIncomeAsync(alice, 1_000);
        await AddIncomeAsync(bob, 2_000);
        string aliceId;
        await using (var db = server.CreateDb()) aliceId = await UserIdOfAsync(alice, db);

        using var scope = server.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<CurrentUser>().UseBackgroundUser(aliceId);
        var scoped = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        var amounts = await scoped.Transactions.Select(t => t.Amount).ToListAsync();
        Assert.Equal(new[] { 1_000m }, amounts);
        // 한 scope에서 사용자를 다시 바꿀 수 없다
        Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<CurrentUser>().UseBackgroundUser("other"));
    }

    // 하위 분류 이름은 보내지 않는다 — 지출은 대분류로 합쳐서만 간다
    [Fact]
    public async Task Input_UsesTopLevelCategoriesOnly()
    {
        var client = await Server().RegisterAndLoginAsync();
        var categories = await client.GetFromJsonAsync<List<JsonElement>>("/api/categories");
        var food = categories!.Single(c => c.GetProperty("name").GetString() == "식비").GetProperty("id").GetInt32();
        var sub = await CreateIdAsync(client, "/api/categories", new { name = "비밀하위QXC", parentId = food });
        var leaf = await CreateIdAsync(client, "/api/categories", new { name = "비밀세부QXD", parentId = sub });
        await CreateIdAsync(client, "/api/transactions", new { date = "2026-11-03", type = "Expense", categoryId = leaf, amount = 7000 });
        await CreateIdAsync(client, "/api/transactions", new { date = "2026-11-04", type = "Expense", categoryId = food, amount = 3000 });

        var preview = await client.GetStringAsync($"{Report}/preview");

        Assert.DoesNotContain("QX", preview);
        using var json = JsonDocument.Parse(preview);
        var target = json.RootElement.GetProperty("categories").GetProperty("targetMonth");
        var item = Assert.Single(target.EnumerateArray());
        Assert.Equal("식비", item.GetProperty("category").GetString());
        Assert.Equal(10000m, item.GetProperty("amount").GetDecimal());
    }

    // ---- 테스트 도우미 ----

    // POST → 202 Accepted 확인, 본문(AiReportResponse) 돌려주기
    private static async Task<JsonElement> RequestAsync(HttpClient client, string url)
    {
        var response = await client.PostAsync(url, null);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("generating", body.GetProperty("status").GetString());
        return body;
    }

    private static async Task<JsonElement> GetReportAsync(HttpClient client, string url) =>
        await client.GetFromJsonAsync<JsonElement>(url);

    // 화면처럼 GET을 되풀이해서 generating이 끝날 때까지 기다린다 (최대 30초)
    private static async Task<JsonElement> WaitDoneAsync(HttpClient client, string url)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var report = await GetReportAsync(client, url);
            if (report.GetProperty("status").GetString() != "generating") return report;
            Assert.True(DateTime.UtcNow < deadline, "AI 분석이 30초 안에 끝나지 않았습니다.");
            await Task.Delay(50);
        }
    }

    private static void AssertFailed(JsonElement report, string code)
    {
        Assert.Equal("failed", report.GetProperty("status").GetString());
        Assert.Equal(code, report.GetProperty("errorCode").GetString());
        Assert.False(string.IsNullOrEmpty(report.GetProperty("errorMessage").GetString()));
    }

    private static async Task AddIncomeAsync(HttpClient client, decimal amount)
    {
        var categories = await client.GetFromJsonAsync<List<JsonElement>>("/api/categories");
        var salary = categories!.Single(c => c.GetProperty("name").GetString() == "급여").GetProperty("id").GetInt32();
        await CreateIdAsync(client, "/api/transactions", new { date = "2026-11-05", type = "Income", categoryId = salary, amount });
    }

    private static async Task<JsonElement> ConsentAsync(HttpClient client, bool enabled)
    {
        var response = await client.PutAsJsonAsync("/api/ai/consent", new { enabled });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<int> CreateIdAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    // 오류 응답이 ProblemDetails이고 화면이 구분할 code가 들어 있는지
    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("detail").GetString()));
    }

    private static async Task<string> UserIdOfAsync(HttpClient client, FinoraDbContext db)
    {
        var me = await client.GetFromJsonAsync<Dictionary<string, string>>("/api/me");
        return db.Users.Single(u => u.Email == me!["email"]).Id;
    }
}
