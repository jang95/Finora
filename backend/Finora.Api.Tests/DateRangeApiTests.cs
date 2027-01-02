using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Finora.Api.Tests;

// 저장하는 날짜는 2000-01-01 ~ 2100-12-31만 받는다. 저금 가입일만 1970-01-01부터다 (DateRules).
// 조회가 이 범위만 보여주므로, 벗어난 날짜가 저장되면 화면에는 안 보이면서 총자산에는 들어가는 기록이 생긴다.
// 0026-07-15: 브라우저 날짜 칸의 연도에 "26"만 쳤을 때 실제로 오는 값이다.
public class DateRangeApiTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private readonly WebApplicationFactory<Program> _server =
        factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000"));

    [Theory]
    [InlineData("0026-07-15")]
    [InlineData("1999-12-31")]
    [InlineData("2101-01-01")]
    public async Task Transaction_RejectsDateOutOfRange(string date)
    {
        var client = await _server.RegisterAndLoginAsync();
        var food = await ExpenseCategoryIdAsync(client);
        object Expense(string on) => new { date = on, type = "Expense", categoryId = food, amount = 12000 };
        var id = await CreateAsync(client, "/api/transactions", Expense("2026-10-14"));

        await AssertDateErrorAsync(await client.PostAsJsonAsync("/api/transactions", Expense(date)), "Date");
        await AssertDateErrorAsync(await client.PutAsJsonAsync($"/api/transactions/{id}", Expense(date)), "Date");

        // 이체도 같은 거래 API로 저장한다
        var bank = await CreateAccountAsync(client, "통장", "Bank");
        var wallet = await CreateAccountAsync(client, "지갑", "Cash");
        await AssertDateErrorAsync(await client.PostAsJsonAsync("/api/transactions",
            new { date, type = "Transfer", amount = 1000, accountId = bank, toAccountId = wallet }), "Date");

        // 거절한 요청은 아무것도 바꾸지 않는다: 원래 거래만 원래 날짜에 남아 있다
        Assert.Equal("2026-10-14", Assert.Single(await LedgerDatesAsync(client, 2026, 10)));
    }

    [Theory]
    [InlineData("0026-07-15")]
    [InlineData("1969-12-31")]
    public async Task Saving_RejectsStartDateOutOfRange(string startDate)
    {
        var client = await _server.RegisterAndLoginAsync();
        object Deposit(string start) => new
        {
            name = "테스트 예금", kind = "Deposit", startDate = start, maturityDate = "2027-02-01",
            interestRate = 3, interestMethod = "MonthlyCompound", openingAmount = 10_000_000,
        };
        var id = await CreateAsync(client, "/api/savings", Deposit("2026-02-01"));

        await AssertDateErrorAsync(await client.PostAsJsonAsync("/api/savings", Deposit(startDate)), "StartDate", firstYear: 1970);
        await AssertDateErrorAsync(await client.PutAsJsonAsync($"/api/savings/{id}", Deposit(startDate)), "StartDate", firstYear: 1970);
        // 기존 금액 계산도 같은 가입일 칸의 값을 받는다. 틀린 날짜로 계산한 금액이 입력칸에 채워지지 않게 한다
        await AssertDateErrorAsync(await client.GetAsync(EstimateUrl(startDate, "2027-02-01")), "StartDate", firstYear: 1970);

        // 목록이 계속 열리고, 원래 저금만 원래 가입일로 남아 있다
        var savings = await client.GetFromJsonAsync<JsonElement>("/api/savings");
        Assert.Equal("2026-02-01", Assert.Single(savings.EnumerateArray()).GetProperty("startDate").GetString());
    }

    // 1990년대에 가입한 청약통장처럼 오래된 저금은 실제 가입일로 적을 수 있다
    [Theory]
    [InlineData("1970-01-01")]
    [InlineData("1995-03-10")]
    public async Task Saving_AcceptsStartDateBefore2000(string startDate)
    {
        var client = await _server.RegisterAndLoginAsync();
        object Housing(string memo) => new { name = "오래된 청약", kind = "Housing", startDate, openingAmount = 5_000_000, memo };
        var id = await CreateAsync(client, "/api/savings", Housing("처음 메모"));

        // 메모만 고쳐 저장해도 가입일이 막히지 않는다
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/savings/{id}", Housing("고친 메모"))).StatusCode);

        // 목록과 기간 합계의 전체 금액에 그대로 보인다
        var saving = Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/savings")).EnumerateArray());
        Assert.Equal((startDate, "고친 메모"), (saving.GetProperty("startDate").GetString(), saving.GetProperty("memo").GetString()));
        var summary = await client.GetFromJsonAsync<JsonElement>("/api/savings/summary?from=2026-01-01&to=2026-12-31");
        Assert.Equal(5_000_000m, summary.GetProperty("totalBalance").GetDecimal());

        // 기존 금액 계산도 같은 가입일을 받는다
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(EstimateUrl(startDate, "2030-01-01"))).StatusCode);

        // 가입일만 그렇다. 가입일 뒤의 날짜여도 입금 기록은 2000년부터다
        await AssertDateErrorAsync(await client.PostAsJsonAsync($"/api/savings/{id}/entries", new { date = "1999-12-31", type = "Deposit", amount = 1000 }), "Date");
    }

    [Theory]
    [InlineData("0027-07-15")]
    [InlineData("2101-01-01")]
    public async Task Saving_RejectsMaturityDateOutOfRange(string maturityDate)
    {
        var client = await _server.RegisterAndLoginAsync();
        object Installment(string maturity) => new
        {
            name = "테스트 적금", kind = "Installment", startDate = "2026-01-10", maturityDate = maturity,
            interestRate = 4.5, paymentType = "Fixed", plannedAmount = 300000,
        };
        var id = await CreateAsync(client, "/api/savings", Installment("2027-01-10"));

        await AssertDateErrorAsync(await client.PostAsJsonAsync("/api/savings", Installment(maturityDate)), "MaturityDate");
        await AssertDateErrorAsync(await client.PutAsJsonAsync($"/api/savings/{id}", Installment(maturityDate)), "MaturityDate");
        // 자유저금의 목표일도 같은 칸이다
        await AssertDateErrorAsync(await client.PostAsJsonAsync("/api/savings",
            new { name = "여행 자금", kind = "Free", startDate = "2026-01-01", maturityDate }), "MaturityDate");
        // 기존 금액 계산도 같은 만기일 칸의 값을 받는다
        await AssertDateErrorAsync(await client.GetAsync(EstimateUrl("2026-01-10", maturityDate)), "MaturityDate");
    }

    [Theory]
    [InlineData("0026-07-15")]
    [InlineData("2101-01-01")]
    public async Task SavingEntryAndClose_RejectDateOutOfRange(string date)
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateAsync(client, "/api/savings", new
        {
            name = "테스트 적금", kind = "Installment", startDate = "2026-01-10", maturityDate = "2027-01-10",
            interestRate = 4.5, paymentType = "Fixed", plannedAmount = 300000,
        });
        var entries = $"/api/savings/{saving}/entries";
        var entry = await CreateAsync(client, entries, new { date = "2026-02-10", type = "Deposit", amount = 300000 });

        await AssertDateErrorAsync(await client.PostAsJsonAsync(entries, new { date, type = "Deposit", amount = 300000 }), "Date");
        await AssertDateErrorAsync(await client.PutAsJsonAsync($"{entries}/{entry}", new { date, type = "Deposit", amount = 300000 }), "Date");
        await AssertDateErrorAsync(await client.PostAsJsonAsync($"/api/savings/{saving}/close", new { type = "Cancel", date, interest = 100 }), "Date");

        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/savings/{saving}");
        Assert.Equal("Active", detail.GetProperty("saving").GetProperty("status").GetString());
        Assert.Equal("2026-02-10", Assert.Single(detail.GetProperty("entries").EnumerateArray()).GetProperty("date").GetString());
    }

    [Theory]
    [InlineData("0026-07-15")]
    [InlineData("1999-12-31")]
    public async Task AccountAndStockTrade_RejectDateOutOfRange(string date)
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌", "Brokerage");

        object Account(string name) => new { name, type = "Brokerage", openingBalance = 0, openingDate = date };
        await AssertDateErrorAsync(await client.PostAsJsonAsync("/api/accounts", Account("새 계좌")), "OpeningDate");
        await AssertDateErrorAsync(await client.PutAsJsonAsync($"/api/accounts/{account}", Account("증권 계좌")), "OpeningDate");

        var stock = await CreateAsync(client, "/api/stocks", new { accountId = account, name = "가짜전자" });
        var trades = $"/api/stocks/{stock}/trades";
        object Buy(string on) => new { date = on, type = "Buy", quantity = 1, price = 1000 };
        var trade = await CreateAsync(client, trades, Buy("2026-03-02"));
        await AssertDateErrorAsync(await client.PostAsJsonAsync(trades, Buy(date)), "Date");
        await AssertDateErrorAsync(await client.PutAsJsonAsync($"{trades}/{trade}", Buy(date)), "Date");
    }

    // 범위의 양 끝 날짜는 저장되고, 저장된 거래는 가계부에서 보인다 ("저장되는 날짜 = 조회되는 날짜")
    [Fact]
    public async Task FirstAndLastDateOfRange_AreSavedAndVisible()
    {
        var client = await _server.RegisterAndLoginAsync();
        var food = await ExpenseCategoryIdAsync(client);

        foreach (var (date, year, month) in new[] { ("2000-01-01", 2000, 1), ("2100-12-31", 2100, 12) })
        {
            await CreateAsync(client, "/api/transactions", new { date, type = "Expense", categoryId = food, amount = 1000 });
            Assert.Equal(date, Assert.Single(await LedgerDatesAsync(client, year, month)));
        }

        await CreateAsync(client, "/api/accounts", new { name = "통장", type = "Bank", openingBalance = 0, openingDate = "2000-01-01" });
        await CreateAsync(client, "/api/savings",
            new { name = "긴 예금", kind = "Deposit", startDate = "2000-01-01", maturityDate = "2100-12-31", interestRate = 3, openingAmount = 1000 });
    }

    // ---- 테스트 도우미 ----

    private static async Task<int> ExpenseCategoryIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/categories")).EnumerateArray()
            .First(c => c.GetProperty("type").GetString() == "Expense").GetProperty("id").GetInt32();

    private static Task<int> CreateAccountAsync(HttpClient client, string name, string type) =>
        CreateAsync(client, "/api/accounts", new { name, type, openingBalance = 0, openingDate = "2026-01-01" });

    private static string EstimateUrl(string startDate, string maturityDate) =>
        $"/api/savings/opening-estimate?paymentType=Fixed&plannedAmount=300000&startDate={startDate}&maturityDate={maturityDate}";

    // 등록하고(201) 새로 생긴 Id를 돌려준다
    private static async Task<int> CreateAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    // 그 달 가계부에 보이는 날짜들
    private static async Task<List<string?>> LedgerDatesAsync(HttpClient client, int year, int month) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/transactions/monthly?year={year}&month={month}"))
            .GetProperty("days").EnumerateArray().Select(d => d.GetProperty("date").GetString()).ToList();

    // 400 + 그 입력칸의 오류 + "받을 수 있는 날짜"를 알려 주는 문구
    private static async Task AssertDateErrorAsync(HttpResponseMessage response, string field, int firstYear = 2000)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out var messages), $"errors에 {field}가 없습니다: {body}");
        Assert.Contains($"{firstYear}년 1월 1일부터 2100년 12월 31일까지", messages[0].GetString());
    }
}
