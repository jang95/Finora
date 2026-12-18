using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
        decimal? MarketValue, decimal? UnrealizedProfit, decimal? ReturnRate,
        string Currency = "KRW", decimal? CurrentExchangeRate = null, decimal? AverageExchangeRate = null,
        decimal? NativeUnrealizedProfit = null, decimal? NativeReturnRate = null);

    private static object Body(int accountId, string name = "가짜전자", string? symbol = null,
        decimal? currentPrice = null, decimal? feeRate = null, decimal? sellTaxRate = null,
        string? currency = null, decimal? currentExchangeRate = null) =>
        new { accountId, name, symbol, currentPrice, feeRate, sellTaxRate, currency, currentExchangeRate };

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

        // StockCalculatorTests와 같은 시나리오를 거래 API로 넣는다
        await AddMainScenarioAsync(client, stock.Id);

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

        await PostTradeAsync(client, id, Trade("Buy", "2026-03-02", quantity: 1, price: 1_000));
        await AssertFieldErrorAsync(await client.PutAsJsonAsync($"/api/stocks/{id}", Body(first)), "accountId");
    }

    [Fact]
    public async Task Delete_RemovesStockWithTrades_AndAccountRulesProtectStocks()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌");
        var id = (await CreateAsync(client, Body(account))).Id;
        await PostTradeAsync(client, id, Trade("Buy", "2026-03-02", quantity: 1, price: 1_000));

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

    private record SummaryDto(decimal MarketValue, decimal CostBasis, decimal UnrealizedProfit, decimal? ReturnRate,
        decimal RealizedProfit, decimal DividendIncome, int UnpricedCount);

    [Fact]
    public async Task Summary_AddsHoldings_CountsUnpricedAtCost()
    {
        var client = await _server.RegisterAndLoginAsync();
        // 아무것도 없으면 0, 수익률은 없음
        Assert.Equal(new SummaryDto(0, 0, 0, null, 0, 0, 0), await client.GetFromJsonAsync<SummaryDto>("/api/stocks/summary"));

        var account = await CreateAccountAsync(client, "증권 계좌");
        // 가: 현재가 있음 (StockCalculatorTests 시나리오: 평가 1,440,000 / 매입 1,425,000 / 평가손익 11,709 / 실현 74,065)
        await AddMainScenarioAsync(client, (await CreateAsync(client, Body(account, name: "가", currentPrice: 72_000m))).Id);
        // 나: 현재가 없음 → 매입금액 10,000으로 센다
        await PostTradeAsync(client, (await CreateAsync(client, Body(account, name: "나"))).Id, Trade("Buy", "2026-03-02", quantity: 10, price: 1_000));
        // 다: 다 팔았음 → 보유 합계에는 없고 실현손익(+50)만 더한다
        var sold = (await CreateAsync(client, Body(account, name: "다", currentPrice: 999m))).Id;
        await PostTradeAsync(client, sold, Trade("Buy", "2026-03-02", quantity: 1, price: 100));
        await PostTradeAsync(client, sold, Trade("Sell", "2026-03-03", quantity: 1, price: 150));

        var summary = await client.GetFromJsonAsync<SummaryDto>("/api/stocks/summary");

        // 수익률은 현재가 있는 종목만: 11,709 ÷ 1,425,000 = 0.82%
        Assert.Equal(new SummaryDto(1_450_000m, 1_435_000m, 11_709m, 0.82m, 74_115m, 0, 1), summary);
    }

    // ---- 매수 / 매도 / 배당 ----

    private record TradeDto(int Id, string Date, string Type, decimal Quantity, decimal Price, decimal Amount, decimal Fee, decimal Tax, string? Memo, decimal NetAmount,
        int? TransactionId = null, int? CategoryId = null, string? CategoryName = null, decimal? ExchangeRate = null);

    private record DetailDto(StockDto Stock, List<TradeDto> Trades);

    private static object Trade(string type, string date, decimal? quantity = null, decimal? price = null,
        decimal? amount = null, decimal? fee = null, decimal? tax = null, string? memo = null,
        bool? recordAsIncome = null, int? categoryId = null, decimal? exchangeRate = null) =>
        new { type, date, quantity, price, amount, fee, tax, memo, recordAsIncome, categoryId, exchangeRate };

    // ---- 외화 종목 (결정 D31 ⑥: 거래마다 환율 저장, 원화 기준 손익에 환차익 포함) ----

    [Fact]
    public async Task ForeignStock_CalculatesInBothCurrencies()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌", openingBalance: 10_000_000);
        // 가짜 미국 종목. 비율을 비우면 외화 기본값(수수료 0.25%, 매도 세금 0%)
        var stock = await CreateAsync(client, Body(account, name: "가짜애플", currency: "usd", currentPrice: 210m, currentExchangeRate: 1_400m));
        Assert.Equal(("USD", 0.25m, 0m), (stock.Currency, stock.FeeRate, stock.SellTaxRate));

        await PostTradeAsync(client, stock.Id, Trade("Buy", "2026-03-02", quantity: 10, price: 200, fee: 5, exchangeRate: 1_300));
        await PostTradeAsync(client, stock.Id, Trade("Sell", "2026-05-04", quantity: 4, price: 220, fee: 2.2m, exchangeRate: 1_350));
        var dividend = await PostTradeAsync(client, stock.Id, Trade("Dividend", "2026-06-20", amount: 10, tax: 1.5m, exchangeRate: 1_380));

        var result = Assert.Single(await ListAsync(client));
        // 달러 기준: 6주, 평균 $200. 평가 6 × 210 = 1,260 − 매입 1,200 − 남은 매수 수수료 3 − 추정 매도 수수료 3.15(센트까지) = 53.85
        Assert.Equal((6m, 200m, 53.85m, 4.49m), (result.Quantity, result.AveragePrice, result.NativeUnrealizedProfit, result.NativeReturnRate));
        // 원화 기준: 매입 10주 × 200 × 1,300 = 2,600,000 → 4주 판 뒤 1,560,000 (매입환율 1,300)
        //   실현 = 4 × 220 × 1,350(1,188,000) − 1,040,000 − 매수 수수료 2,600 − 매도 수수료 2.2 × 1,350(2,970) = 142,430
        //   평가 = 6 × 210 × 1,400 = 1,764,000. 평가손익 = 1,764,000 − 1,560,000 − 3,900 − 4,410(0.25%, 원 미만 버림) = 195,690
        Assert.Equal((1_560_000m, 1_300m, 142_430m, 1_764_000m, 195_690m, 12.54m),
            (result.CostBasis, result.AverageExchangeRate, result.RealizedProfit, result.MarketValue, result.UnrealizedProfit, result.ReturnRate));
        // 배당 (10 − 1.5) × 1,380 = 11,730원. 가계부 수입도 원화
        Assert.Equal(11_730m, result.DividendIncome);
        Assert.Equal((11_730m, 1_380m), (dividend.NetAmount, dividend.ExchangeRate));
        Assert.Equal(11_730m, (await LedgerAsync(dividend.TransactionId))!.Amount);

        // 예수금: 10,000,000 − (2,000 + 5) × 1,300 + (880 − 2.2) × 1,350 + 11,730 = 8,590,260
        Assert.Equal(8_590_260m, await BalanceAsync(client, account));
    }

    [Fact]
    public async Task ForeignStock_RoundingKeepsCashAndProfitInStep()
    {
        // 반올림이 걸리는 값(소수 주, 환율 소수 넷째 자리)으로도 "예수금 변화 = 실현손익 + 배당"이 1전까지 맞아야 한다.
        // 손익(ToKrw → Calculate)과 예수금(SQL)·가계부가 같은 환산 규칙을 쓰는지 확인한다
        var client = await _server.RegisterAndLoginAsync();
        const decimal opening = 1_000_000m;
        var account = await CreateAccountAsync(client, "증권 계좌", openingBalance: opening);
        var stock = await CreateAsync(client, Body(account, name: "가짜애플", currency: "USD"));

        await PostTradeAsync(client, stock.Id, Trade("Buy", "2026-03-02", quantity: 0.123456m, price: 210.5m, fee: 0.01m, exchangeRate: 1_400.0005m));
        var dividend = await PostTradeAsync(client, stock.Id, Trade("Dividend", "2026-04-10", amount: 10, tax: 1, exchangeRate: 1_300.0005m));
        await PostTradeAsync(client, stock.Id, Trade("Sell", "2026-05-04", quantity: 0.123456m, price: 220.33m, fee: 0.02m, exchangeRate: 1_350.1234m));

        var result = Assert.Single(await ListAsync(client));
        Assert.Equal(0m, result.Quantity);
        // 다 판 종목: 들어온 돈 − 나간 돈 = 실현손익 + 배당
        Assert.Equal(await BalanceAsync(client, account) - opening, result.RealizedProfit + result.DividendIncome);
        // 가계부 배당 수입 = 투자 화면 배당 = 거래의 예수금 변화
        Assert.Equal(result.DividendIncome, (await LedgerAsync(dividend.TransactionId))!.Amount);
        Assert.Equal(result.DividendIncome, dividend.NetAmount);
        // 손으로: 배당 Money(10 × 1,300.0005) − Money(1 × 1,300.0005) = 13,000.01 − 1,300.00 = 11,700.01
        Assert.Equal(11_700.01m, result.DividendIncome);
    }

    [Fact]
    public async Task ForeignStock_WithoutCurrentRate_CountsAsUnpriced()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌", openingBalance: 10_000_000);
        // 현재가는 있지만 지금 환율이 없으면 원화 평가를 할 수 없다 → 매입금액으로 센다
        var stock = await CreateAsync(client, Body(account, name: "가짜애플", currency: "USD", currentPrice: 210m));
        await PostTradeAsync(client, stock.Id, Trade("Buy", "2026-03-02", quantity: 10, price: 200, exchangeRate: 1_300));

        var result = Assert.Single(await ListAsync(client));
        Assert.Equal(((decimal?)null, (decimal?)null, 2_600_000m), (result.MarketValue, result.UnrealizedProfit, result.CostBasis));
        var summary = await client.GetFromJsonAsync<SummaryDto>("/api/stocks/summary");
        Assert.Equal((2_600_000m, 1), (summary!.MarketValue, summary.UnpricedCount));
    }

    [Fact]
    public async Task ForeignTrade_UpdateRate_RecalculatesLedgerAndRequiresRate()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌");
        var stock = await CreateAsync(client, Body(account, name: "가짜애플", currency: "USD"));
        var dividend = await PostTradeAsync(client, stock.Id, Trade("Dividend", "2026-04-10", amount: 10, exchangeRate: 1_300));
        Assert.Equal(13_000m, (await LedgerAsync(dividend.TransactionId))!.Amount);

        var url = $"/api/stocks/{stock.Id}/trades/{dividend.Id}";
        var updated = await client.PutAsJsonAsync(url, Trade("Dividend", "2026-04-10", amount: 10, exchangeRate: 1_350));
        updated.EnsureSuccessStatusCode();
        Assert.Equal(13_500m, (await LedgerAsync(dividend.TransactionId))!.Amount);
        // 수정할 때도 환율이 필수
        await AssertFieldErrorAsync(await client.PutAsJsonAsync(url, Trade("Dividend", "2026-04-10", amount: 10)), "exchangeRate");
    }

    [Fact]
    public async Task JpyStock_EstimatesInWholeYen()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌", openingBalance: 10_000_000);
        var stock = await CreateAsync(client, Body(account, name: "가짜토요타", currency: "JPY", currentPrice: 1_600m, currentExchangeRate: 9.5m));
        await PostTradeAsync(client, stock.Id, Trade("Buy", "2026-03-02", quantity: 100, price: 1_500, fee: 30, exchangeRate: 9.2m));

        var result = Assert.Single(await ListAsync(client));
        // 엔화 기준: 160,000 − 150,000 − 매수 수수료 30 − 추정 매도 수수료 400(0.25%, 엔 미만 버림) = 9,570엔 (6.38%)
        Assert.Equal((9_570m, 6.38m), (result.NativeUnrealizedProfit, result.NativeReturnRate));
        // 원화: 매입 150,000 × 9.2 = 1,380,000 / 평가 160,000 × 9.5 = 1,520,000
        //   평가손익 = 1,520,000 − 1,380,000 − 276(수수료 30 × 9.2) − 3,800(0.25%) = 135,924
        Assert.Equal((1_380_000m, 1_520_000m, 135_924m), (result.CostBasis, result.MarketValue, result.UnrealizedProfit));
    }

    [Fact]
    public async Task ForeignStock_ValidatesCurrencyAndRates()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌");

        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", Body(account, currency: "XYZ")), "currency");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", Body(account, currency: "USD", currentExchangeRate: 0)), "currentExchangeRate");

        var usd = await CreateAsync(client, Body(account, name: "가짜애플", currency: "USD"));
        var url = $"/api/stocks/{usd.Id}/trades";
        // 외화 거래는 환율이 필수
        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, Trade("Buy", "2026-03-02", quantity: 1, price: 100)), "exchangeRate");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, Trade("Buy", "2026-03-02", quantity: 1, price: 100, exchangeRate: 1_300.12345m)), "exchangeRate");
        await PostTradeAsync(client, usd.Id, Trade("Buy", "2026-03-02", quantity: 1, price: 100, exchangeRate: 1_300));
        // 거래가 생긴 뒤에는 통화를 바꿀 수 없다. 통화를 비워 보내면 지금 통화(USD) 유지
        await AssertFieldErrorAsync(await client.PutAsJsonAsync($"/api/stocks/{usd.Id}", Body(account, name: "가짜애플", currency: "KRW")), "currency");
        Assert.Equal("USD", (await UpdateAsync(client, usd.Id, Body(account, name: "가짜애플 2"))).Currency);

        // 원화 종목에 환율을 보내면 버린다 (원화는 환율 1)
        var krw = await CreateAsync(client, Body(account, name: "가짜전자", currentExchangeRate: 1_300m));
        Assert.Null(krw.CurrentExchangeRate);
        var trade = await PostTradeAsync(client, krw.Id, Trade("Buy", "2026-03-02", quantity: 1, price: 1_000, exchangeRate: 1_300));
        Assert.Equal((-1_000m, (decimal?)null), (trade.NetAmount, trade.ExchangeRate));
    }

    [Fact]
    public async Task Detail_ReturnsCalculationAndTradesNewestFirst()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body(await CreateAccountAsync(client, "증권 계좌"), currentPrice: 72_000m))).Id;
        await AddMainScenarioAsync(client, id);
        await PostTradeAsync(client, id, Trade("Dividend", "2026-06-20", amount: 7_220, tax: 1_111, memo: " 중간배당 "));

        var detail = (await client.GetFromJsonAsync<DetailDto>($"/api/stocks/{id}"))!;

        Assert.Equal(71_250m, detail.Stock.AveragePrice);
        Assert.Equal(6_109m, detail.Stock.DividendIncome);
        Assert.Equal(["2026-06-20", "2026-06-01", "2026-05-04", "2026-04-01", "2026-03-02"], detail.Trades.Select(t => t.Date));
        // 예수금 변화: 배당 7,220 − 1,111 / 매도 450,000 − 70 − 810 / 매수 −(700,000 + 100)
        Assert.Equal([6_109m, -300_030m, 449_120m, -800_120m, -700_100m], detail.Trades.Select(t => t.NetAmount));
        // 배당은 수량·단가를 쓰지 않고, 메모 앞뒤 공백은 지운다
        Assert.Equal((0m, 0m, "중간배당"), (detail.Trades[0].Quantity, detail.Trades[0].Price, detail.Trades[0].Memo));
    }

    [Fact]
    public async Task Sell_CannotExceedHoldingOnThatDate()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body(await CreateAccountAsync(client, "증권 계좌")))).Id;
        await PostTradeAsync(client, id, Trade("Buy", "2026-03-02", quantity: 10, price: 1_000));

        await AssertFieldErrorAsync(await client.PostAsJsonAsync($"/api/stocks/{id}/trades", Trade("Sell", "2026-03-03", quantity: 11, price: 1_000)), "quantity");
        // 매수일보다 앞선 날에는 가진 게 없다
        await AssertFieldErrorAsync(await client.PostAsJsonAsync($"/api/stocks/{id}/trades", Trade("Sell", "2026-03-01", quantity: 1, price: 1_000)), "quantity");
        // 같은 날 산 뒤에 판 것은 된다 (먼저 입력한 매수 → 나중에 입력한 매도)
        await PostTradeAsync(client, id, Trade("Sell", "2026-03-02", quantity: 10, price: 1_100));
        Assert.Equal(0m, (await ListAsync(client))[0].Quantity);
    }

    [Fact]
    public async Task Sell_SubmittedTwiceAtOnce_OnlyOneSaved()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body(await CreateAccountAsync(client, "증권 계좌")))).Id;
        await PostTradeAsync(client, id, Trade("Buy", "2026-03-02", quantity: 10, price: 1_000));

        // "10주 매도"를 두 번 동시에 보낸다 (버튼 두 번 누름). 종목 잠금이 없으면 둘 다 통과해 -10주가 된다
        var sell = Trade("Sell", "2026-03-03", quantity: 10, price: 1_000);
        var responses = await Task.WhenAll(
            client.PostAsJsonAsync($"/api/stocks/{id}/trades", sell),
            client.PostAsJsonAsync($"/api/stocks/{id}/trades", sell));

        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.BadRequest],
            responses.Select(r => r.StatusCode).Order().ToArray());
        Assert.Equal(0m, (await ListAsync(client))[0].Quantity);
    }

    [Fact]
    public async Task UpdateOrDeleteBuy_CannotBreakLaterSell()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body(await CreateAccountAsync(client, "증권 계좌")))).Id;
        var buy = await PostTradeAsync(client, id, Trade("Buy", "2026-03-02", quantity: 10, price: 1_000));
        var sell = await PostTradeAsync(client, id, Trade("Sell", "2026-05-04", quantity: 5, price: 1_200));

        // 매수 수량을 3주로 줄이거나, 매수일을 매도 뒤로 옮기면 5월 매도가 보유수량보다 많아진다
        await AssertFieldErrorAsync(await client.PutAsJsonAsync($"/api/stocks/{id}/trades/{buy.Id}", Trade("Buy", "2026-03-02", quantity: 3, price: 1_000)), "quantity");
        await AssertFieldErrorAsync(await client.PutAsJsonAsync($"/api/stocks/{id}/trades/{buy.Id}", Trade("Buy", "2026-05-05", quantity: 10, price: 1_000)), "quantity");
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/stocks/{id}/trades/{buy.Id}")).StatusCode);
        // 실패한 요청은 아무것도 바꾸지 않았다
        Assert.Equal(5m, (await ListAsync(client))[0].Quantity);

        // 5주로 줄이는 것은 괜찮다. 매도를 먼저 지우면 매수도 지울 수 있다
        var updated = await client.PutAsJsonAsync($"/api/stocks/{id}/trades/{buy.Id}", Trade("Buy", "2026-03-02", quantity: 5, price: 1_000));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/stocks/{id}/trades/{sell.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/stocks/{id}/trades/{buy.Id}")).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<DetailDto>($"/api/stocks/{id}"))!.Trades);
    }

    [Fact]
    public async Task Trade_RejectsInvalidInput()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌");
        var id = (await CreateAsync(client, Body(account))).Id;
        var url = $"/api/stocks/{id}/trades";

        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, Trade("Buy", "2999-01-01", quantity: 1, price: 1_000)), "date");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, Trade("Buy", "2026-03-02", quantity: 0, price: 1_000)), "quantity");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, Trade("Buy", "2026-03-02", quantity: 0.0000001m, price: 1_000)), "quantity");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, Trade("Buy", "2026-03-02", quantity: 1)), "price");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, Trade("Buy", "2026-03-02", quantity: 1, price: 1_000, fee: -1)), "fee");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, Trade("Dividend", "2026-03-02")), "amount");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, Trade("Dividend", "2026-03-02", amount: 1_000, tax: 1_001)), "tax");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, new { date = "2026-03-02", quantity = 1, price = 1_000 }), "type");
        // 매수에는 세금이 없다 (저장해도 예수금·손익에 안 들어가 숫자가 어긋난다)
        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, Trade("Buy", "2026-03-02", quantity: 1, price: 1_000, tax: 1)), "tax");
        // 1조 정확히는 DB 칸 numeric(18,6)에 안 들어간다 → 500이 아니라 400
        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, Trade("Buy", "2026-03-02", quantity: 1_000_000_000_000m, price: 0.000001m)), "quantity");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync(url, Trade("Buy", "2026-03-02", quantity: 1, price: 1_000_000_000_000m)), "price");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", Body(account, name: "큰값", currentPrice: 1_000_000_000_000m)), "currentPrice");
        // 없는 종목, 그리고 다른 종목의 거래 Id
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/stocks/999999/trades", Trade("Buy", "2026-03-02", quantity: 1, price: 1))).StatusCode);
        var other = (await CreateAsync(client, Body(await CreateAccountAsync(client, "다른 증권")))).Id;
        var trade = await PostTradeAsync(client, other, Trade("Buy", "2026-03-02", quantity: 1, price: 1));
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/stocks/{id}/trades/{trade.Id}")).StatusCode);
    }

    // ---- 증권 계좌 예수금 (결정 D31: 매수는 빠지고 매도·배당은 더해진다) ----

    private static async Task<decimal> BalanceAsync(HttpClient client, int accountId) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/accounts")).EnumerateArray()
            .Single(a => a.GetProperty("id").GetInt32() == accountId).GetProperty("balance").GetDecimal();

    [Fact]
    public async Task Balance_FollowsTradeCreateUpdateDelete()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌", openingBalance: 2_000_000);
        var bank = await CreateAccountAsync(client, "통장", type: "Bank", openingBalance: 100_000);
        var id = (await CreateAsync(client, Body(account))).Id;

        await AddMainScenarioAsync(client, id);
        var dividend = await PostTradeAsync(client, id, Trade("Dividend", "2026-06-20", amount: 7_220, tax: 1_111));

        // 2,000,000 − 700,100 − 800,120 + 449,120 − 300,030 + 6,109 = 654,979. 다른 계좌는 그대로
        Assert.Equal(654_979m, await BalanceAsync(client, account));
        Assert.Equal(100_000m, await BalanceAsync(client, bank));
        // 총자산에는 주식도 들어간다. 현재가가 없어서 매입금액 1,425,000으로 센다 → 754,979 + 1,425,000
        var summary = await client.GetFromJsonAsync<JsonElement>("/api/accounts/summary");
        Assert.Equal(
            (754_979m, 1_425_000m, 2_179_979m),
            (summary.GetProperty("accountTotal").GetDecimal(), summary.GetProperty("stockTotal").GetDecimal(), summary.GetProperty("totalAssets").GetDecimal()));

        // 매도 단가를 91,000으로 고치면 매도 금액이 5,000 늘어난다
        var sell = (await client.GetFromJsonAsync<DetailDto>($"/api/stocks/{id}"))!.Trades.Single(t => t.Type == "Sell");
        var updated = await client.PutAsJsonAsync($"/api/stocks/{id}/trades/{sell.Id}", Trade("Sell", "2026-05-04", quantity: 5, price: 91_000, fee: 70, tax: 810));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(659_979m, await BalanceAsync(client, account));

        // 배당을 지우면 세후 6,109가 빠진다
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/stocks/{id}/trades/{dividend.Id}")).StatusCode);
        Assert.Equal(653_870m, await BalanceAsync(client, account));
    }

    [Fact]
    public async Task Balance_IgnoresTradesBeforeOpeningDate_AndRoundsLikeCalculator()
    {
        var client = await _server.RegisterAndLoginAsync();
        // 5월 1일 기준 예수금 500,000. 그 전에 산 주식은 이미 기준 금액에 반영되어 있다고 본다
        var account = await CreateAccountAsync(client, "증권 계좌", openingBalance: 500_000, openingDate: "2026-05-01");
        var id = (await CreateAsync(client, Body(account))).Id;
        await PostTradeAsync(client, id, Trade("Buy", "2026-04-01", quantity: 10, price: 1_000));
        Assert.Equal(500_000m, await BalanceAsync(client, account));

        // 1주 × 0.005원 = 0.005 → 사사오입 0.01 (은행가 반올림이면 0.00). DB 계산과 StockCalculator가 같은 규칙인지 확인한다
        await PostTradeAsync(client, id, Trade("Buy", "2026-05-01", quantity: 1, price: 0.005m));
        Assert.Equal(499_999.99m, await BalanceAsync(client, account));
        Assert.Equal(10_000.01m, (await ListAsync(client))[0].CostBasis);
        // 보유수량에는 기준일 전 매수도 들어간다
        Assert.Equal(11m, (await ListAsync(client))[0].Quantity);
    }

    // ---- 배당 → 가계부 수입 (결정 D31: 세후 금액, 계좌는 연결하지 않음) ----

    private record LedgerDto(decimal Amount, string Date, int? CategoryId, string? Memo, int? AccountId);

    // 연결된 가계부 수입 거래 (없으면 null). 소유자 확인 없이 DB에서 바로 본다
    private async Task<LedgerDto?> LedgerAsync(int? transactionId)
    {
        if (transactionId is null) return null;
        await using var db = _server.CreateDb();
        return await db.Transactions.IgnoreQueryFilters()
            .Where(t => t.Id == transactionId)
            .Select(t => new LedgerDto(t.Amount, t.Date.ToString(), t.CategoryId, t.Memo, t.AccountId))
            .SingleOrDefaultAsync();
    }

    [Fact]
    public async Task Dividend_RecordsAfterTaxIncomeWithoutAccount()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client, "증권 계좌", openingBalance: 100_000);
        var id = (await CreateAsync(client, Body(account))).Id;

        var dividend = await PostTradeAsync(client, id, Trade("Dividend", "2026-06-20", amount: 7_220, tax: 1_111));

        // 기본 카테고리 "배당", 세후 6,109, 메모 "종목 이름 배당", 계좌 없음 (예수금에 이미 들어가서)
        Assert.Equal("배당", dividend.CategoryName);
        var ledger = (await LedgerAsync(dividend.TransactionId))!;
        Assert.Equal(6_109m, ledger.Amount);
        Assert.Equal("가짜전자 배당", ledger.Memo);
        Assert.Null(ledger.AccountId);
        // 예수금에는 한 번만 들어간다 (가계부 수입이 계좌에 연결되지 않았으므로)
        Assert.Equal(106_109m, await BalanceAsync(client, account));
        // 가계부에서 이 수입에 계좌를 붙이면 두 번 세게 되므로 막는다
        var link = await client.PutAsJsonAsync($"/api/transactions/{dividend.TransactionId}",
            new { date = "2026-06-20", type = "Income", categoryId = dividend.CategoryId, amount = 6_109, accountId = account });
        await AssertFieldErrorAsync(link, "accountId");
    }

    [Fact]
    public async Task Dividend_LedgerFollowsUpdateAndDelete()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body(await CreateAccountAsync(client, "증권 계좌")))).Id;
        var categories = await client.GetFromJsonAsync<JsonElement>("/api/categories");
        var otherIncome = categories.EnumerateArray().Single(c => c.GetProperty("name").GetString() == "기타수입").GetProperty("id").GetInt32();
        var expense = categories.EnumerateArray().First(c => c.GetProperty("type").GetString() == "Expense").GetProperty("id").GetInt32();

        var dividend = await PostTradeAsync(client, id, Trade("Dividend", "2026-06-20", amount: 10_000, tax: 1_540, memo: "결산배당", categoryId: otherIncome));
        Assert.Equal(("기타수입", "결산배당"), (dividend.CategoryName, (await LedgerAsync(dividend.TransactionId))!.Memo));

        // 금액·날짜를 고치면 수입도 따라 바뀐다. 카테고리를 비워 보내면 지금 카테고리 유지
        var url = $"/api/stocks/{id}/trades/{dividend.Id}";
        (await client.PutAsJsonAsync(url, Trade("Dividend", "2026-06-21", amount: 20_000, tax: 3_080))).EnsureSuccessStatusCode();
        var ledger = (await LedgerAsync(dividend.TransactionId))!;
        Assert.Equal((16_920m, "2026-06-21", otherIncome), (ledger.Amount, ledger.Date, ledger.CategoryId));

        // 지출 카테고리는 안 된다
        await AssertFieldErrorAsync(await client.PutAsJsonAsync(url, Trade("Dividend", "2026-06-21", amount: 20_000, categoryId: expense)), "categoryId");

        // 함께 기록을 끄면 수입이 지워지고, 다시 켜면 새로 생긴다
        var off = (await (await client.PutAsJsonAsync(url, Trade("Dividend", "2026-06-21", amount: 20_000, recordAsIncome: false)))
            .Content.ReadFromJsonAsync<TradeDto>())!;
        Assert.Null(off.TransactionId);
        Assert.Null(await LedgerAsync(dividend.TransactionId));
        // 값을 보내지 않으면 지금 상태(꺼짐)를 유지한다 → 몰래 다시 생기지 않는다
        var omitted = (await (await client.PutAsJsonAsync(url, Trade("Dividend", "2026-06-21", amount: 20_000)))
            .Content.ReadFromJsonAsync<TradeDto>())!;
        Assert.Null(omitted.TransactionId);
        var on = (await (await client.PutAsJsonAsync(url, Trade("Dividend", "2026-06-21", amount: 20_000, recordAsIncome: true)))
            .Content.ReadFromJsonAsync<TradeDto>())!;
        Assert.Equal("배당", on.CategoryName);

        // 가계부에서 이 수입을 지출로 바꿔 놓았어도, 배당을 고치면 다시 수입이 된다
        await using (var db = _server.CreateDb())
        {
            await db.Transactions.IgnoreQueryFilters().Where(t => t.Id == on.TransactionId)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.Type, Data.Entities.TransactionType.Expense));
        }
        (await client.PutAsJsonAsync(url, Trade("Dividend", "2026-06-21", amount: 20_000))).EnsureSuccessStatusCode();
        await using (var db = _server.CreateDb())
        {
            Assert.Equal(Data.Entities.TransactionType.Income,
                await db.Transactions.IgnoreQueryFilters().Where(t => t.Id == on.TransactionId).Select(t => t.Type).SingleAsync());
        }

        // 배당 기록을 지우면 수입도 지운다
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(url)).StatusCode);
        Assert.Null(await LedgerAsync(on.TransactionId));
    }

    [Fact]
    public async Task Dividend_ChangedToBuyOrStockDeleted_RemovesLedgerIncome()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body(await CreateAccountAsync(client, "증권 계좌")))).Id;
        var first = await PostTradeAsync(client, id, Trade("Dividend", "2026-06-20", amount: 5_000));
        var second = await PostTradeAsync(client, id, Trade("Dividend", "2026-07-20", amount: 5_000));

        // 배당을 매수로 바꾸면 수입이 아니게 된다
        var changed = await client.PutAsJsonAsync($"/api/stocks/{id}/trades/{first.Id}", Trade("Buy", "2026-06-20", quantity: 1, price: 1_000));
        Assert.Null((await changed.Content.ReadFromJsonAsync<TradeDto>())!.TransactionId);
        Assert.Null(await LedgerAsync(first.TransactionId));

        // 종목을 지우면 남은 배당의 수입도 함께 지운다
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/stocks/{id}")).StatusCode);
        Assert.Null(await LedgerAsync(second.TransactionId));
    }

    // ---- 테스트 도우미 ----

    // StockCalculatorTests.MainScenario와 같은 거래 (매수 → 매수 → 일부 매도 → 매수)
    private static async Task AddMainScenarioAsync(HttpClient client, int stockId)
    {
        await PostTradeAsync(client, stockId, Trade("Buy", "2026-03-02", quantity: 10, price: 70_000, fee: 100));
        await PostTradeAsync(client, stockId, Trade("Buy", "2026-04-01", quantity: 10, price: 80_000, fee: 120));
        await PostTradeAsync(client, stockId, Trade("Sell", "2026-05-04", quantity: 5, price: 90_000, fee: 70, tax: 810));
        await PostTradeAsync(client, stockId, Trade("Buy", "2026-06-01", quantity: 5, price: 60_000, fee: 30));
    }

    private static async Task<TradeDto> PostTradeAsync(HttpClient client, int stockId, object body)
    {
        var response = await client.PostAsJsonAsync($"/api/stocks/{stockId}/trades", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TradeDto>())!;
    }

    private static async Task<int> CreateAccountAsync(
        HttpClient client, string name, string type = "Brokerage", decimal openingBalance = 0, string openingDate = "2026-01-01")
    {
        var response = await client.PostAsJsonAsync("/api/accounts", new { name, type, openingBalance, openingDate });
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

    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(body.GetProperty("errors").EnumerateObject(), e => e.Name.Equals(field, StringComparison.OrdinalIgnoreCase));
    }
}
