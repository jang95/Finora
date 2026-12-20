using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Finora.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace Finora.Api.Tests;

// AI 월간 분석 API (결정 D38). 실제 Claude API는 부르지 않는다 — FakeAiAnalysisClient가 정해 둔 답을 돌려준다.
public class AiApiTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    // xUnit은 테스트마다 이 클래스를 새로 만든다 → 테스트마다 새 가짜 클라이언트
    private readonly FakeAiAnalysisClient _fake = new();

    // 키가 "설정된" 서버 (가짜 키 + 가짜 클라이언트). dailyLimit: 하루 횟수 제한
    private WebApplicationFactory<Program> Server(int dailyLimit = 10) => factory.WithWebHostBuilder(b => b
        .UseSetting("Auth:LoginPermitPerMinute", "1000")
        .UseSetting("Ai:DailyLimitPerUser", dailyLimit.ToString())
        .WithAiFake(_fake));

    private const string Report = "/api/ai/reports/2026/11";

    [Fact]
    public async Task Status_WithoutKey_ReportsNotConfigured_AndGenerateReturns503()
    {
        // 기본 서버는 키가 빈 값 (DisableAi)
        var server = factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000"));
        var client = await server.RegisterAndLoginAsync();
        await ConsentAsync(client, true);

        var status = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.False(status.GetProperty("configured").GetBoolean());
        Assert.True(status.GetProperty("consented").GetBoolean());

        var response = await client.PostAsync(Report, null);
        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "not_configured");
    }

    [Fact]
    public async Task Generate_WithoutConsent_Returns403_AndSendsNothing()
    {
        var client = await Server().RegisterAndLoginAsync();

        var response = await client.PostAsync(Report, null);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "consent_required");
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
    public async Task Generate_SavesReport_ThenGetReturnsIt()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Report)).StatusCode);

        var created = await client.PostAsync(Report, null);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);

        var report = await client.GetFromJsonAsync<JsonElement>(Report);
        Assert.Equal(2026, report.GetProperty("year").GetInt32());
        Assert.Equal(11, report.GetProperty("month").GetInt32());
        Assert.Equal("claude-opus-5-5", report.GetProperty("model").GetString());
        Assert.Equal("이번 달 요약입니다.", report.GetProperty("report").GetProperty("summary").GetString());
        Assert.Equal("식비", report.GetProperty("report").GetProperty("spending")[0].GetProperty("category").GetString());
    }

    [Fact]
    public async Task Generate_Twice_OverwritesSameMonth()
    {
        var server = Server();
        var client = await server.RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        await client.PostAsync(Report, null);

        _fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("다시 만든 요약"));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(Report, null)).StatusCode);

        var report = await client.GetFromJsonAsync<JsonElement>(Report);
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

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(Report, null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/ai/reports/2026/10", null)).StatusCode);
        var third = await client.PostAsync(Report, null);

        await AssertProblemAsync(third, HttpStatusCode.TooManyRequests, "daily_limit");
        Assert.Equal(2, _fake.UserContents.Count);
        var status = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.Equal(2, status.GetProperty("usedToday").GetInt32());
        Assert.Equal(2, status.GetProperty("dailyLimit").GetInt32());
    }

    [Fact]
    public async Task Generate_WhileRunning_Returns409()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = client.PostAsync(Report, null);
        await _fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = await client.PostAsync(Report, null);
        _fake.Hold.SetResult();

        await AssertProblemAsync(second, HttpStatusCode.Conflict, "in_progress");
        Assert.Equal(HttpStatusCode.OK, (await first).StatusCode);
    }

    [Fact]
    public async Task Generate_InvalidAiJson_Returns502_AndSavesNothing()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        // 다른 달에 저장된 분석이 있어도 실패한 답이 건드리지 않는다
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/ai/reports/2026/10", null)).StatusCode);
        _fake.Respond = () => FakeAiAnalysisClient.Completion("{\"summary\": 123}");

        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.BadGateway, "ai_invalid");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Report)).StatusCode);

        _fake.Respond = () => FakeAiAnalysisClient.Completion("JSON이 아닌 문장");
        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.BadGateway, "ai_invalid");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Report)).StatusCode);

        // 같은 달에 이미 있던 분석도 실패한 답으로 덮어쓰지 않는다
        _fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("이전 분석"));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(Report, null)).StatusCode);
        _fake.Respond = () => FakeAiAnalysisClient.Completion("{\"summary\": 123}");
        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.BadGateway, "ai_invalid");
        var kept = await client.GetFromJsonAsync<JsonElement>(Report);
        Assert.Equal("이전 분석", kept.GetProperty("report").GetProperty("summary").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/ai/reports/2026/10")).StatusCode);
    }

    [Fact]
    public async Task Generate_Refusal_Returns502_AndKeepsPreviousReport()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        await client.PostAsync(Report, null);

        _fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("거절인데 온 글"), "refusal", "cyber");
        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.BadGateway, "ai_refused");

        // 이전 결과는 그대로 남는다 (실패한 답으로 덮어쓰지 않는다)
        var report = await client.GetFromJsonAsync<JsonElement>(Report);
        Assert.Equal("이번 달 요약입니다.", report.GetProperty("report").GetProperty("summary").GetString());
    }

    [Fact]
    public async Task Generate_MaxTokens_Returns502()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Respond = () => FakeAiAnalysisClient.Completion("{\"summary\": \"잘린", "max_tokens");

        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.BadGateway, "ai_failed");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Report)).StatusCode);
    }

    [Fact]
    public async Task Generate_AiBusy_Returns503()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Respond = () => throw new Finora.Api.Services.Ai.AiClientException(Finora.Api.Services.Ai.AiClientFailure.Busy, "busy");

        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.ServiceUnavailable, "ai_busy");
    }

    [Fact]
    public async Task RevokeConsent_DeletesAllReports()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        await client.PostAsync(Report, null);
        await client.PostAsync("/api/ai/reports/2026/10", null);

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
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(Report, null)).StatusCode);
        var sent = Assert.Single(_fake.UserContents);

        // 미리보기와 실제로 보낸 입력이 글자 하나까지 같다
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

    // AI를 기다리는 사이 동의를 끄면 결과를 저장하지 않는다 (저장 직전 사용자 행을 잠그고 다시 확인)
    [Fact]
    public async Task RevokeConsent_WhileGenerating_DoesNotSave()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var generating = client.PostAsync(Report, null);
        await _fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await ConsentAsync(client, false);
        _fake.Hold.SetResult();

        await AssertProblemAsync(await generating, HttpStatusCode.Forbidden, "consent_required");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Report)).StatusCode);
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

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(Report, null)).StatusCode);
        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.TooManyRequests, "daily_limit");

        clock.UtcNow = clock.UtcNow.AddMinutes(2); // 2026-12-21 00:01 KST
        var status = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.Equal(0, status.GetProperty("usedToday").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(Report, null)).StatusCode);
    }

    // 실패한 시도(거절)도 비용이 들 수 있어 하루 횟수에 들어간다
    [Fact]
    public async Task FailedAttempt_StillCountsTowardDailyLimit()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Respond = () => FakeAiAnalysisClient.Completion("", "refusal", "cyber");

        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.BadGateway, "ai_refused");

        var status = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.Equal(1, status.GetProperty("usedToday").GetInt32());
    }

    // AI 호출이 예외로 끝나도 진행 중 표시(문)가 풀려서 다음 요청은 409가 아니다
    [Fact]
    public async Task AfterClientException_NextRequestIsNotBlocked()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Respond = () => throw new Finora.Api.Services.Ai.AiClientException(Finora.Api.Services.Ai.AiClientFailure.Unavailable, "down");
        await AssertProblemAsync(await client.PostAsync(Report, null), HttpStatusCode.BadGateway, "ai_failed");

        _fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("이번에는 성공"));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(Report, null)).StatusCode);
    }

    // 사용자가 기다리다 요청을 취소해도(화면 이탈) 이미 시작한 분석은 끝까지 받아 저장한다
    [Fact]
    public async Task RequestCancelled_WhileGenerating_StillSaves()
    {
        var client = await Server().RegisterAndLoginAsync();
        await ConsentAsync(client, true);
        _fake.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var cancel = new CancellationTokenSource();
        var generating = client.PostAsync(Report, null, cancel.Token);
        await _fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cancel.Cancel();
        _fake.Hold.SetResult();
        // 테스트 서버(TestServer)는 서버 쪽 처리가 끝나야 취소를 돌려줄 수 있어서, 답을 풀어 준 뒤에 기다린다. 결과(취소 또는 200)는 상관없다
        try { await generating.WaitAsync(TimeSpan.FromSeconds(30)); } catch (OperationCanceledException) { }

        // 저장은 요청과 따로 끝나므로 잠시 기다리며 확인한다
        var saved = false;
        for (var i = 0; i < 50 && !saved; i++)
        {
            saved = (await client.GetAsync(Report)).StatusCode == HttpStatusCode.OK;
            if (!saved) await Task.Delay(100);
        }
        Assert.True(saved);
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

    private static async Task<string> UserIdOfAsync(HttpClient client, Finora.Api.Data.FinoraDbContext db)
    {
        var me = await client.GetFromJsonAsync<Dictionary<string, string>>("/api/me");
        return db.Users.Single(u => u.Email == me!["email"]).Id;
    }
}
