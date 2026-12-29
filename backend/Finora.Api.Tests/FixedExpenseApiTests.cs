using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Finora.Api.Tests;

// 고정 지출 등록·수정·삭제 (결정 D40). 다른 사용자 데이터 접근은 UserIsolationTests에서 확인한다.
public class FixedExpenseApiTests : IClassFixture<PostgresApiFactory>
{
    // 시작 시각: 한국 2026-12-10 12:00. 테스트가 실제 날짜에 따라 달라지지 않게 시계를 고정한다
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 10, 3, 0, 0, TimeSpan.Zero));
    private readonly WebApplicationFactory<Program> _server;

    public FixedExpenseApiTests(PostgresApiFactory factory)
    {
        _server = factory.WithWebHostBuilder(b => b
            .UseSetting("Auth:LoginPermitPerMinute", "1000")
            .ConfigureTestServices(services => services.AddSingleton<TimeProvider>(_clock)));
    }

    private record ItemDto(
        int Id, string Name, decimal Amount, int PaymentDay, int CategoryId, string CategoryName,
        int? AccountId, string? AccountName, bool IsActive, string? NextDate, bool MoveToBusinessDay);

    private record ListDto(decimal MonthlyTotal, List<ItemDto> Items);

    private record CategoryDto(int Id, string Name, string Type);

    private static object Body(int categoryId, string name = "넷플릭스", decimal amount = 17000, int paymentDay = 25, int? accountId = null, bool? isActive = null) =>
        new { name, amount, paymentDay, categoryId, accountId, isActive };

    [Fact]
    public async Task Create_ReturnsItemWithNextDate()
    {
        var client = await _server.RegisterAndLoginAsync();
        var category = await CategoryIdAsync(client, "문화·여가");
        var account = await CreateAccountAsync(client);

        var created = await CreateAsync(client, Body(category, name: " 넷플릭스 ", accountId: account));

        Assert.Equal(new ItemDto(created.Id, "넷플릭스", 17000m, 25, category, "문화·여가", account, "생활비 통장", true, "2026-12-25", false), created);
        // 이번 달 결제일(5일)이 지났으면 다음 달부터
        Assert.Equal("2027-01-05", (await CreateAsync(client, Body(category, paymentDay: 5))).NextDate);
    }

    // 시작하는 달 (결정 D42). 오늘은 2026-12-10
    [Fact]
    public async Task StartMonth_ThisMonth_RecordsPassedPaymentImmediately()
    {
        var client = await _server.RegisterAndLoginAsync();
        var categoryId = await CategoryIdAsync(client, "문화·여가");
        object StartBody(int paymentDay, string startMonth) =>
            new { name = "넷플릭스", amount = 17000, paymentDay, categoryId, startMonth };

        // 5일은 지났다 → 12월 5일 거래가 바로 생기고 다음은 1월
        var passed = await CreateAsync(client, StartBody(5, "2026-12-01"));
        Assert.Equal("2027-01-05", passed.NextDate);
        // 25일은 남았다 → 거래 없이 12월 25일부터. 오늘(10일)은 작업자가 적는다
        Assert.Equal("2026-12-25", (await CreateAsync(client, StartBody(25, "2026-12-01"))).NextDate);
        Assert.Equal("2026-12-10", (await CreateAsync(client, StartBody(10, "2026-12-01"))).NextDate);

        await using var db = _server.CreateDb();
        var transaction = Assert.Single(await db.Transactions.IgnoreQueryFilters().Where(t => t.CategoryId == categoryId).ToListAsync());
        Assert.Equal((new DateOnly(2026, 12, 5), 17000m, (int?)passed.Id), (transaction.Date, transaction.Amount, transaction.FixedExpenseId));
    }

    [Fact]
    public async Task StartMonth_Later_IsKeptWhenPaymentDayChanges()
    {
        var client = await _server.RegisterAndLoginAsync();
        var categoryId = await CategoryIdAsync(client, "문화·여가");
        var body = new { name = "무료 체험 뒤 결제", amount = 17000, paymentDay = 25, categoryId, startMonth = "2027-03-01" };

        var created = await CreateAsync(client, body);
        Assert.Equal("2027-03-25", created.NextDate);
        // 결제일을 바꾸거나 멈췄다 다시 시작해도 3월 전에는 적지 않는다
        Assert.Equal("2027-03-20", (await UpdateAsync(client, created.Id, Body(categoryId, paymentDay: 20))).NextDate);
        await UpdateAsync(client, created.Id, Body(categoryId, paymentDay: 20, isActive: false));
        Assert.Equal("2027-03-20", (await UpdateAsync(client, created.Id, Body(categoryId, paymentDay: 20, isActive: true))).NextDate);
    }

    [Theory]
    [InlineData("2026-11-01")]
    [InlineData("2027-12-01")]
    public async Task StartMonth_OutOfRange_Returns400(string startMonth)
    {
        var client = await _server.RegisterAndLoginAsync();
        var categoryId = await CategoryIdAsync(client, "문화·여가");
        var response = await client.PostAsJsonAsync("/api/fixed-expenses",
            new { name = "넷플릭스", amount = 17000, paymentDay = 25, categoryId, startMonth });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetAll_SortsByNextDateAndExcludesPausedFromTotal()
    {
        var client = await _server.RegisterAndLoginAsync();
        var category = await CategoryIdAsync(client, "주거·통신");
        await CreateAsync(client, Body(category, name: "쉬는 구독", amount: 9900, paymentDay: 11, isActive: false));
        await CreateAsync(client, Body(category, name: "통신비", amount: 55000.5m, paymentDay: 5));
        await CreateAsync(client, Body(category, name: "넷플릭스", amount: 17000, paymentDay: 25));

        var list = await ListAsync(client);

        Assert.Equal(["넷플릭스", "통신비", "쉬는 구독"], list.Items.Select(i => i.Name));
        Assert.Equal(72000.5m, list.MonthlyTotal);
        // 일시정지 중이면 다음 결제 날짜가 없다
        Assert.Null(list.Items[2].NextDate);
    }

    [Fact]
    public async Task Update_PauseAndResume_SkipsPaymentsWhilePaused()
    {
        var client = await _server.RegisterAndLoginAsync();
        var category = await CategoryIdAsync(client, "문화·여가");
        var id = (await CreateAsync(client, Body(category, paymentDay: 11))).Id;

        await UpdateAsync(client, id, Body(category, paymentDay: 11, isActive: false));
        // isActive 없이 고치면 일시정지가 유지된다
        Assert.False((await UpdateAsync(client, id, Body(category, paymentDay: 11, amount: 19000))).IsActive);

        // 12월 20일 재개: 쉬는 동안 지나간 12월 11일 결제는 건너뛰고 1월부터
        // (시계를 더 멀리 옮기면 로그인 Cookie가 만료되어 401이 된다)
        _clock.UtcNow = new DateTimeOffset(2026, 12, 20, 3, 0, 0, TimeSpan.Zero);
        var resumed = await UpdateAsync(client, id, Body(category, paymentDay: 11, isActive: true));
        Assert.Equal("2027-01-11", resumed.NextDate);
    }

    [Fact]
    public async Task Update_RecalculatesNextDateWhenPaymentDayChanges()
    {
        var client = await _server.RegisterAndLoginAsync();
        var category = await CategoryIdAsync(client, "문화·여가");
        var id = (await CreateAsync(client, Body(category, paymentDay: 10))).Id;

        // 오늘이 결제일인데 아직 적기 전이면, 금액만 고쳐도 오늘 결제는 남아 있다
        Assert.Equal("2026-12-10", (await UpdateAsync(client, id, Body(category, paymentDay: 10, amount: 1000))).NextDate);
        Assert.Equal("2026-12-20", (await UpdateAsync(client, id, Body(category, paymentDay: 20))).NextDate);

        // 이번 달에 이미 적었으면 결제일을 뒤로 바꿔도 다음 달부터
        await using (var db = _server.CreateDb())
        {
            await db.FixedExpenses.IgnoreQueryFilters().Where(f => f.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.LastRecordedDate, new DateOnly(2026, 12, 10)));
        }
        Assert.Equal("2027-01-28", (await UpdateAsync(client, id, Body(category, paymentDay: 28))).NextDate);
    }

    [Fact]
    public async Task MoveToBusinessDay_ShowsMovedDateAndCanBeTurnedOff()
    {
        var client = await _server.RegisterAndLoginAsync();
        var categoryId = await CategoryIdAsync(client, "주거·통신");

        // 2026-12-26은 토요일 → 월요일
        var created = await CreateAsync(client, new { name = "통신비", amount = 55000, paymentDay = 26, categoryId, moveToBusinessDay = true });
        Assert.True(created.MoveToBusinessDay);
        Assert.Equal("2026-12-28", created.NextDate);

        Assert.Equal("2026-12-26", (await UpdateAsync(client, created.Id, Body(categoryId, paymentDay: 26))).NextDate);

        // 27일(일)에 체크 없이 등록하면 이미 지난 결제지만, 체크를 켜면 28일(월) 결제가 남아 있다
        // (로그인 Cookie는 14일이라 17일 뒤에는 새 사용자로 로그인한다)
        _clock.UtcNow = new DateTimeOffset(2026, 12, 27, 3, 0, 0, TimeSpan.Zero);
        client = await _server.RegisterAndLoginAsync();
        categoryId = await CategoryIdAsync(client, "주거·통신");
        var late = await CreateAsync(client, Body(categoryId, paymentDay: 26));
        Assert.Equal("2027-01-26", late.NextDate);
        var moved = new { name = "통신비", amount = 55000, paymentDay = 26, categoryId, moveToBusinessDay = true };
        Assert.Equal("2026-12-28", (await UpdateAsync(client, late.Id, moved)).NextDate);
        // 다시 끄면 이미 지난 26일 결제를 뒤늦게 적지 않고 다음 달부터
        Assert.Equal("2027-01-26", (await UpdateAsync(client, late.Id, Body(categoryId, paymentDay: 26))).NextDate);
    }

    private record PaymentDto(string Name, decimal Amount, string Date);

    private record UpcomingDto(decimal RemainingTotal, int RemainingCount, List<PaymentDto> Upcoming);

    [Fact]
    public async Task Upcoming_ReturnsRemainingOfThisMonthAndNearestThree()
    {
        var client = await _server.RegisterAndLoginAsync();
        Assert.Empty((await client.GetFromJsonAsync<UpcomingDto>("/api/fixed-expenses/upcoming"))!.Upcoming);

        var category = await CategoryIdAsync(client, "문화·여가");
        await CreateAsync(client, Body(category, name: "1월", amount: 1000, paymentDay: 5));
        await CreateAsync(client, Body(category, name: "25일", amount: 2000, paymentDay: 25));
        await CreateAsync(client, Body(category, name: "20일", amount: 3000.5m, paymentDay: 20));
        await CreateAsync(client, Body(category, name: "1월 말", amount: 4000, paymentDay: 9));
        await CreateAsync(client, Body(category, name: "쉼", amount: 5000, paymentDay: 15, isActive: false));

        var result = (await client.GetFromJsonAsync<UpcomingDto>("/api/fixed-expenses/upcoming"))!;

        Assert.Equal(5000.5m, result.RemainingTotal);
        Assert.Equal(2, result.RemainingCount);
        Assert.Equal(
            [new PaymentDto("20일", 3000.5m, "2026-12-20"), new PaymentDto("25일", 2000m, "2026-12-25"), new PaymentDto("1월", 1000m, "2027-01-05")],
            result.Upcoming);
    }

    [Fact]
    public async Task Delete_RemovesItem()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body(await CategoryIdAsync(client, "문화·여가")))).Id;

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/fixed-expenses/{id}")).StatusCode);
        Assert.Empty((await ListAsync(client)).Items);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/fixed-expenses/{id}")).StatusCode);
    }

    [Fact]
    public async Task Create_RejectsInvalidInput()
    {
        var client = await _server.RegisterAndLoginAsync();
        var category = await CategoryIdAsync(client, "문화·여가");
        var income = await CategoryIdAsync(client, "급여");

        await AssertFieldErrorAsync(client, Body(category, name: "  "), "name");
        await AssertFieldErrorAsync(client, Body(category, amount: 0), "amount");
        await AssertFieldErrorAsync(client, Body(category, amount: 0.001m), "amount");
        await AssertFieldErrorAsync(client, Body(category, paymentDay: 0), "paymentDay");
        await AssertFieldErrorAsync(client, Body(category, paymentDay: 32), "paymentDay");
        await AssertFieldErrorAsync(client, Body(income), "categoryId");
        await AssertFieldErrorAsync(client, Body(category, accountId: int.MaxValue), "accountId");
        await AssertFieldErrorAsync(client, new { name = "통신비", amount = 1000, categoryId = category }, "paymentDay");
    }

    [Fact]
    public async Task CategoryAndAccountInUse_AreProtected()
    {
        var client = await _server.RegisterAndLoginAsync();
        var category = await CategoryIdAsync(client, "문화·여가");
        var account = await CreateAccountAsync(client);
        var id = (await CreateAsync(client, Body(category, accountId: account))).Id;

        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/categories/{category}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/accounts/{account}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SetAccountActiveAsync(client, account, false)).StatusCode);

        // 일시정지하면 계좌를 "사용 안 함"으로 바꿀 수 있고, 그 상태로 이름은 고칠 수 있지만 재개는 막는다
        await UpdateAsync(client, id, Body(category, accountId: account, isActive: false));
        Assert.Equal(HttpStatusCode.OK, (await SetAccountActiveAsync(client, account, false)).StatusCode);
        await UpdateAsync(client, id, Body(category, name: "새 이름", accountId: account));
        var resume = await client.PutAsJsonAsync($"/api/fixed-expenses/{id}", Body(category, accountId: account, isActive: true));
        Assert.Equal(HttpStatusCode.BadRequest, resume.StatusCode);
    }

    // 사용자를 지우면 고정 지출도 카테고리·계좌와 함께 지워진다 (NoAction 외래 키가 막지 않는지 확인)
    [Fact]
    public async Task DeletingUser_RemovesFixedExpenses()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body(await CategoryIdAsync(client, "문화·여가"), accountId: await CreateAccountAsync(client)))).Id;

        await using var db = _server.CreateDb();
        var userId = await db.FixedExpenses.IgnoreQueryFilters().Where(f => f.Id == id).Select(f => f.UserId).SingleAsync();
        await db.Users.Where(u => u.Id == userId).ExecuteDeleteAsync();

        Assert.False(await db.FixedExpenses.IgnoreQueryFilters().AnyAsync(f => f.Id == id));
    }

    // ---- 테스트 도우미 ----

    private static async Task<int> CategoryIdAsync(HttpClient client, string name) =>
        (await client.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == name).Id;

    private static async Task<int> CreateAccountAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/accounts", AccountBody(true));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static Task<HttpResponseMessage> SetAccountActiveAsync(HttpClient client, int id, bool isActive) =>
        client.PutAsJsonAsync($"/api/accounts/{id}", AccountBody(isActive));

    private static object AccountBody(bool isActive) =>
        new { name = "생활비 통장", type = "Bank", openingBalance = 100000, openingDate = "2026-01-01", isActive };

    private static async Task<ItemDto> CreateAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/fixed-expenses", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ItemDto>())!;
    }

    private static async Task<ItemDto> UpdateAsync(HttpClient client, int id, object body)
    {
        var response = await client.PutAsJsonAsync($"/api/fixed-expenses/{id}", body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ItemDto>())!;
    }

    private static async Task<ListDto> ListAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<ListDto>("/api/fixed-expenses"))!;

    private static async Task AssertFieldErrorAsync(HttpClient client, object body, string field)
    {
        var response = await client.PostAsJsonAsync("/api/fixed-expenses", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(json.GetProperty("errors").EnumerateObject(), e => e.Name.Equals(field, StringComparison.OrdinalIgnoreCase));
    }
}
