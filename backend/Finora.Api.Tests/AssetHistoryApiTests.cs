using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Finora.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Finora.Api.Tests;

// 자산 변화 그래프 API (GET /api/accounts/history, 결정 D36). 다른 사용자 데이터는 UserIsolationTests에서 확인한다.
// 날짜는 모두 오늘보다 앞선 2026년 상반기라 "오늘 이후 달은 빠진다" 규칙에 걸리지 않는다. 금액은 가짜 예시다.
public class AssetHistoryApiTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private readonly WebApplicationFactory<Program> _server =
        factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000"));

    private record HistoryDto(string Month, string Date, decimal AccountTotal, decimal SavingTotal, decimal StockTotal, decimal TotalAssets);

    [Fact]
    public async Task History_AccountCountsFromOpeningDate_AndFollowsTransactions()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", "Bank", 100000, "2026-03-10");
        await AddTransactionAsync(client, "Income", 50000, bank, "2026-04-05");

        var history = await HistoryAsync(client, "2026-01-01", "2026-05-20");

        // 달마다 하나씩. 기준일은 그달 말일, 마지막 달은 to(5월 20일)
        Assert.Equal(["2026-01", "2026-02", "2026-03", "2026-04", "2026-05"], history.Select(h => h.Month));
        Assert.Equal(["2026-01-31", "2026-02-28", "2026-03-31", "2026-04-30", "2026-05-20"], history.Select(h => h.Date));
        // 계좌 기준일(3월 10일) 전 달에는 계좌가 없던 것으로 본다 → 0
        Assert.Equal([0m, 0m, 100000m, 150000m, 150000m], history.Select(h => h.AccountTotal));
        Assert.Equal(history.Select(h => h.AccountTotal), history.Select(h => h.TotalAssets));
    }

    [Fact]
    public async Task History_TransferAndSavingDepositMoveMoneyWithoutChangingTotal()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", "Bank", 100000, "2026-01-01");
        var wallet = await CreateAccountAsync(client, "지갑", "Cash", 100000, "2026-01-01");
        // 이체: 통장 → 지갑 (내 돈의 위치만 바뀐다)
        (await client.PostAsJsonAsync("/api/transactions",
            new { date = "2026-02-10", type = "Transfer", amount = 30000, accountId = bank, toAccountId = wallet })).EnsureSuccessStatusCode();
        // 저금 입금: 통장 → 저금 (계좌에서 빠진 만큼 저금이 는다)
        var saving = await client.PostAsJsonAsync("/api/savings", new { name = "비상금", kind = "Free", startDate = "2026-01-01" });
        var savingId = (await saving.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        (await client.PostAsJsonAsync($"/api/savings/{savingId}/entries",
            new { date = "2026-03-05", type = "Deposit", amount = 20000, accountId = bank })).EnsureSuccessStatusCode();

        var history = await HistoryAsync(client, "2026-01-01", "2026-03-31");

        Assert.Equal([200000m, 200000m, 200000m], history.Select(h => h.TotalAssets));
        Assert.Equal([200000m, 200000m, 180000m], history.Select(h => h.AccountTotal));
        Assert.Equal([0m, 0m, 20000m], history.Select(h => h.SavingTotal));
    }

    [Fact]
    public async Task History_StocksUseCostBasis_AfterBuyAndSell()
    {
        var client = await _server.RegisterAndLoginAsync();
        var brokerage = await CreateAccountAsync(client, "증권 계좌", "Brokerage", 1000000, "2026-01-01");
        // 현재가를 넣어도 그래프는 평가금액이 아니라 매입금액을 쓴다
        var stockResponse = await client.PostAsJsonAsync("/api/stocks", new { accountId = brokerage, name = "가짜전자", currentPrice = 99999 });
        Assert.Equal(HttpStatusCode.Created, stockResponse.StatusCode);
        var stock = (await stockResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        (await client.PostAsJsonAsync($"/api/stocks/{stock}/trades",
            new { type = "Buy", date = "2026-02-02", quantity = 10, price = 1000, fee = 0, tax = 0 })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"/api/stocks/{stock}/trades",
            new { type = "Sell", date = "2026-03-03", quantity = 4, price = 1500, fee = 0, tax = 0 })).EnsureSuccessStatusCode();

        var history = await HistoryAsync(client, "2026-01-01", "2026-03-31");

        // 1월: 아직 안 삼. 2월: 10주 × 1,000 = 10,000. 3월: 4주를 팔아 6주 × 1,000 = 6,000 (이동평균 매입가 유지)
        Assert.Equal([0m, 10000m, 6000m], history.Select(h => h.StockTotal));
        // 예수금(계좌): 산 돈은 빠지고 판 돈(4 × 1,500)은 들어온다
        Assert.Equal([1000000m, 990000m, 996000m], history.Select(h => h.AccountTotal));
        Assert.Equal([1000000m, 1000000m, 1002000m], history.Select(h => h.TotalAssets));
    }

    [Fact]
    public async Task History_SkipsMonthsAfterToday()
    {
        var client = await _server.RegisterAndLoginAsync();
        var today = KoreaTime.Today(TimeProvider.System);
        var lastMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);

        // 기간 끝이 두 달 뒤여도 이번 달까지만, 이번 달 기준일은 오늘
        var history = await HistoryAsync(client, lastMonth.ToString("yyyy-MM-dd"), today.AddMonths(2).ToString("yyyy-MM-dd"));

        Assert.Equal(2, history.Count);
        Assert.Equal(today.ToString("yyyy-MM-dd"), history[1].Date);
    }

    [Fact]
    public async Task History_RejectsMoreThan24MonthsAndReversedRange()
    {
        var client = await _server.RegisterAndLoginAsync();

        // 2024-01 ~ 2025-12 = 24개월 → 허용, 2024-01 ~ 2026-01 = 25개월 → 400
        Assert.Equal(24, (await HistoryAsync(client, "2024-01-01", "2025-12-31")).Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/accounts/history?from=2024-01-01&to=2026-01-31")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/accounts/history?from=2026-03-01&to=2026-02-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/accounts/history?from=2026-03-01")).StatusCode);
    }

    // ---- 도우미 ----

    private static async Task<List<HistoryDto>> HistoryAsync(HttpClient client, string from, string to) =>
        (await client.GetFromJsonAsync<List<HistoryDto>>($"/api/accounts/history?from={from}&to={to}"))!;

    private static async Task<int> CreateAccountAsync(HttpClient client, string name, string type, decimal openingBalance, string openingDate)
    {
        var response = await client.PostAsJsonAsync("/api/accounts", new { name, type, openingBalance, openingDate });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static async Task AddTransactionAsync(HttpClient client, string type, decimal amount, int accountId, string date)
    {
        var categories = await client.GetFromJsonAsync<JsonElement>("/api/categories");
        var categoryId = categories.EnumerateArray().First(c => c.GetProperty("type").GetString() == type).GetProperty("id").GetInt32();
        var response = await client.PostAsJsonAsync("/api/transactions", new { date, type, categoryId, amount, accountId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }
}
