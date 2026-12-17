using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Finora.Api.Data.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Finora.Api.Tests;

// 주식 종목 등록·수정·삭제와 계산 결과 (결정 D31). 다른 사용자 데이터 접근은 UserIsolationTests에서 확인한다.
// 종목·가격은 모두 가짜 예시다.
public class StockApiTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private readonly WebApplicationFactory<Program> _server =
        factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000"));

    private record StockDto(
        int Id, int AccountId, string AccountName, string Name, string? Symbol,
        decimal? CurrentPrice, DateTime? PriceUpdatedAt, decimal FeeRate, decimal SellTaxRate,
        decimal Quantity, decimal AveragePrice, decimal CostBasis, decimal RealizedProfit, decimal DividendIncome,
        decimal? MarketValue, decimal? UnrealizedProfit, decimal? ReturnRate);

    private static object Body(int accountId, string name = "가짜전자", string? symbol = null,
        decimal? currentPrice = null, decimal? feeRate = null, decimal? sellTaxRate = null) =>
        new { accountId, name, symbol, currentPrice, feeRate, sellTaxRate };

    [Fact]
    public async Task Create_UsesDefaultRatesAndStartsEmpty()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌");

        var stock = await CreateAsync(client, Body(account, name: " 가짜전자 ", symbol: " 000000 "));

        Assert.Equal("가짜전자", stock.Name);
        Assert.Equal("000000", stock.Symbol);
        Assert.Equal("증권 계좌", stock.AccountName);
        // 비율을 비우면 기본값 (키움 수수료 0.015%, 2026년 매도 세금 0.20%)
        Assert.Equal(0.015m, stock.FeeRate);
        Assert.Equal(0.20m, stock.SellTaxRate);
        Assert.Equal(0m, stock.Quantity);
        // 현재가가 없으면 평가 관련 값과 기준 시각도 없다
        Assert.Null(stock.PriceUpdatedAt);
        Assert.Null(stock.UnrealizedProfit);
        Assert.Equal(stock, Assert.Single(await ListAsync(client)));
    }

    [Fact]
    public async Task List_CalculatesFromTrades_LikeKiwoom()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌");
        var stock = await CreateAsync(client, Body(account, currentPrice: 72_000m));

        // 거래 API는 다음 단계라 DB에 직접 넣는다. StockCalculatorTests의 시나리오와 같다
        await AddTradesAsync(stock.Id,
            (StockTradeType.Buy, "2026-03-02", 10, 70_000, 100, 0),
            (StockTradeType.Buy, "2026-04-01", 10, 80_000, 120, 0),
            (StockTradeType.Sell, "2026-05-04", 5, 90_000, 70, 810),
            (StockTradeType.Buy, "2026-06-01", 5, 60_000, 30, 0));

        var result = Assert.Single(await ListAsync(client));

        Assert.Equal(20m, result.Quantity);
        Assert.Equal(71_250m, result.AveragePrice);
        Assert.Equal(74_065m, result.RealizedProfit);
        Assert.Equal(1_440_000m, result.MarketValue);
        Assert.Equal(11_709m, result.UnrealizedProfit);
        Assert.Equal(0.82m, result.ReturnRate);
    }

    [Fact]
    public async Task Update_PriceTimeChangesOnlyWhenPriceChanges()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌");
        var id = (await CreateAsync(client, Body(account))).Id;

        var priced = await UpdateAsync(client, id, Body(account, currentPrice: 50_000m, feeRate: 0.0036m));
        Assert.Equal(50_000m, priced.CurrentPrice);
        Assert.Equal(0.0036m, priced.FeeRate);
        Assert.NotNull(priced.PriceUpdatedAt);

        // 이름만 바꾸면 현재가 기준 시각은 그대로. 비율을 비우면 지금 값을 유지한다
        var renamed = await UpdateAsync(client, id, Body(account, name: "가짜화학", currentPrice: 50_000m));
        Assert.Equal(priced.PriceUpdatedAt, renamed.PriceUpdatedAt);
        Assert.Equal(0.0036m, renamed.FeeRate);

        // 현재가를 지우면 기준 시각도 지운다
        Assert.Null((await UpdateAsync(client, id, Body(account, name: "가짜화학"))).PriceUpdatedAt);
    }

    [Fact]
    public async Task Save_RejectsInvalidInput()
    {
        var client = await _server.RegisterAndLoginAsync();
        var brokerage = await CreateAccountAsync(client, "증권 계좌");
        var bank = await CreateAccountAsync(client, "통장", type: "Bank");
        await CreateAsync(client, Body(brokerage));

        // 증권 계좌가 아니거나 없는 계좌
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", Body(bank)), "accountId");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", Body(999_999)), "accountId");
        // 같은 계좌에 같은 이름 (다른 증권 계좌에는 괜찮다)
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", Body(brokerage)), "name");
        await CreateAsync(client, Body(await CreateAccountAsync(client, "다른 증권")));
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", Body(brokerage, name: " ")), "name");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", Body(brokerage, name: "B", currentPrice: -1)), "currentPrice");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", Body(brokerage, name: "B", currentPrice: 0.0000001m)), "currentPrice");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", Body(brokerage, name: "B", feeRate: 11)), "feeRate");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", Body(brokerage, name: "B", sellTaxRate: 0.00001m)), "sellTaxRate");
    }

    [Fact]
    public async Task Update_CannotMoveStockWithTradesToAnotherAccount()
    {
        var client = await _server.RegisterAndLoginAsync();
        var first = await CreateAccountAsync(client, "증권 계좌");
        var second = await CreateAccountAsync(client, "다른 증권");
        var id = (await CreateAsync(client, Body(first))).Id;

        // 거래가 없으면 옮길 수 있다
        Assert.Equal(second, (await UpdateAsync(client, id, Body(second))).AccountId);

        await AddTradesAsync(id, (StockTradeType.Buy, "2026-03-02", 1, 1_000, 0, 0));
        await AssertFieldErrorAsync(await client.PutAsJsonAsync($"/api/stocks/{id}", Body(first)), "accountId");
    }

    [Fact]
    public async Task Delete_RemovesStockWithTrades_AndAccountRulesProtectStocks()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌");
        var id = (await CreateAsync(client, Body(account))).Id;
        await AddTradesAsync(id, (StockTradeType.Buy, "2026-03-02", 1, 1_000, 0, 0));

        // 종목이 있는 계좌는 지울 수 없고, 증권이 아닌 종류로 바꿀 수도 없다
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/accounts/{account}")).StatusCode);
        var toBank = new { name = "증권 계좌", type = "Bank", openingBalance = 0, openingDate = "2026-01-01" };
        await AssertFieldErrorAsync(await client.PutAsJsonAsync($"/api/accounts/{account}", toBank), "type");

        // 종목을 지우면 거래내역도 함께 지워지고, 그다음에는 계좌를 지울 수 있다
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/stocks/{id}")).StatusCode);
        await using (var db = _server.CreateDb())
        {
            Assert.False(await db.StockTrades.IgnoreQueryFilters().AnyAsync(t => t.StockId == id));
        }
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/stocks/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/accounts/{account}")).StatusCode);
    }

    // ---- 테스트 도우미 ----

    private static async Task<int> CreateAccountAsync(HttpClient client, string name, string type = "Brokerage")
    {
        var response = await client.PostAsJsonAsync("/api/accounts", new { name, type, openingBalance = 0, openingDate = "2026-01-01" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static async Task<StockDto> CreateAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/stocks", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StockDto>())!;
    }

    private static async Task<StockDto> UpdateAsync(HttpClient client, int id, object body)
    {
        var response = await client.PutAsJsonAsync($"/api/stocks/{id}", body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StockDto>())!;
    }

    private static async Task<List<StockDto>> ListAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<StockDto>>("/api/stocks"))!;

    // 거래를 DB에 직접 넣는다. 소유자는 종목의 UserId와 같게 (Global Query Filter를 꺼야 종목이 보인다)
    // params: 인자를 몇 개든 쉼표로 이어 넘길 수 있다 (TypeScript의 ...rest 매개변수와 같음)
    private async Task AddTradesAsync(int stockId, params (StockTradeType Type, string Date, decimal Quantity, decimal Price, decimal Fee, decimal Tax)[] trades)
    {
        await using var db = _server.CreateDb();
        var userId = (await db.Stocks.IgnoreQueryFilters().SingleAsync(s => s.Id == stockId)).UserId;
        var now = DateTime.UtcNow;
        foreach (var t in trades)
        {
            db.StockTrades.Add(new StockTrade
            {
                UserId = userId, StockId = stockId, Type = t.Type, Date = DateOnly.Parse(t.Date),
                Quantity = t.Quantity, Price = t.Price, Fee = t.Fee, Tax = t.Tax, CreatedAt = now, UpdatedAt = now,
            });
            // 하나씩 저장해서 Id가 넣은 순서대로 매겨지게 한다 (같은 날 거래 순서 = Id 순서)
            await db.SaveChangesAsync();
        }
    }

    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(body.GetProperty("errors").EnumerateObject(), e => e.Name.Equals(field, StringComparison.OrdinalIgnoreCase));
    }
}
