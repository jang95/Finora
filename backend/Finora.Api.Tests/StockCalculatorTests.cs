using Finora.Api.Data.Entities;
using Finora.Api.Services;

namespace Finora.Api.Tests;

// 주식 계산 (결정 D31). 서버·DB 없이 StockCalculator만 확인한다.
// 기대값은 손으로 계산한 값이다 (SavingCalculatorTests 설명 참고). 종목·가격은 모두 가짜 예시다.
public class StockCalculatorTests
{
    // 키움 잔고 화면과 같은 비율: 수수료 0.015%, 매도 세금 0.20% (2026년 증권거래세 + 농어촌특별세)
    private static readonly StockCostRates Kiwoom = new(FeeRate: 0.015m, SellTaxRate: 0.20m);

    // 계획서 Phase 10 완료 기준 시나리오: 매수 → 추가 매수 → 일부 매도 → 추가 매수
    private static List<StockTrade> MainScenario() =>
    [
        Buy(1, new DateOnly(2026, 3, 2), 10, 70_000m, fee: 100m),
        Buy(2, new DateOnly(2026, 4, 1), 10, 80_000m, fee: 120m),
        Sell(3, new DateOnly(2026, 5, 4), 5, 90_000m, fee: 70m, tax: 810m),
        Buy(4, new DateOnly(2026, 6, 1), 5, 60_000m, fee: 30m),
    ];

    [Fact]
    public void TwoBuys_AveragePriceIsMovingAverage()
    {
        // (10 × 70,000 + 10 × 80,000) ÷ 20 = 1,500,000 ÷ 20 = 75,000. 수수료는 평균매수가에 넣지 않는다
        var result = StockCalculator.Calculate(MainScenario().Take(2), currentPrice: null, Kiwoom);

        Assert.Equal(20m, result.Quantity);
        Assert.Equal(75_000m, result.AveragePrice);
        Assert.Equal(1_500_000m, result.CostBasis);
        Assert.Equal(0m, result.RealizedProfit);
    }

    [Fact]
    public void BuySellBuy_MatchesHandCalculation()
    {
        var result = StockCalculator.Calculate(MainScenario(), currentPrice: 72_000m, Kiwoom);

        // 매도 5주: 매도금액 450,000 − 매입금액(75,000 × 5) 375,000 − 매수 수수료 220의 5/20 = 55 − 매도 수수료 70 − 세금 810 = 74,065
        Assert.Equal(74_065m, result.RealizedProfit);
        // 매도해도 평균매수가는 75,000 그대로 → 남은 15주 매입금액 1,125,000 + 추가 매수 300,000 = 1,425,000 ÷ 20주 = 71,250
        Assert.Equal(20m, result.Quantity);
        Assert.Equal(71_250m, result.AveragePrice);
        Assert.Equal(1_425_000m, result.CostBasis);
        // 평가금액 20 × 72,000 = 1,440,000
        // 추정 매도 수수료 1,440,000 × 0.015% = 216 / 추정 매도 세금 1,440,000 × 0.20% = 2,880
        // 남은 매수 수수료 = 220 − 매도로 빠진 55 + 30 = 195
        // 평가손익 (키움 식) = 1,440,000 − 1,425,000 − (195 + 216 + 2,880) = 11,709
        // 수익률 = 11,709 ÷ 1,425,000 × 100 = 0.8216…% → 0.82
        Assert.Equal(1_440_000m, result.MarketValue);
        Assert.Equal(216m, result.EstimatedSellFee);
        Assert.Equal(2_880m, result.EstimatedSellTax);
        Assert.Equal(11_709m, result.UnrealizedProfit);
        Assert.Equal(0.82m, result.ReturnRate);
        Assert.Equal(320m, result.TotalFee);
        Assert.Equal(810m, result.TotalTax);
    }

    [Fact]
    public void InputOrder_DoesNotMatter()
    {
        // 거래를 뒤섞어 넣어도 날짜순으로 계산한다
        var shuffled = MainScenario();
        shuffled.Reverse();

        var result = StockCalculator.Calculate(shuffled, currentPrice: 72_000m, Kiwoom);

        Assert.Equal(74_065m, result.RealizedProfit);
        Assert.Equal(71_250m, result.AveragePrice);
    }

    [Fact]
    public void Dividend_AddsAfterTaxIncome_WithoutChangingHolding()
    {
        // 세전 7,220 − 배당소득세 1,111 = 6,109
        var trades = MainScenario();
        trades.Add(Dividend(5, new DateOnly(2026, 6, 20), 7_220m, tax: 1_111m));

        var result = StockCalculator.Calculate(trades, currentPrice: null, Kiwoom);

        Assert.Equal(6_109m, result.DividendIncome);
        Assert.Equal(20m, result.Quantity);
        Assert.Equal(71_250m, result.AveragePrice);
        Assert.Equal(810m + 1_111m, result.TotalTax);
    }

    [Fact]
    public void WithoutCurrentPrice_ValuationIsNull()
    {
        var result = StockCalculator.Calculate(MainScenario(), currentPrice: null, Kiwoom);

        Assert.Null(result.MarketValue);
        Assert.Null(result.EstimatedSellFee);
        Assert.Null(result.UnrealizedProfit);
        Assert.Null(result.ReturnRate);
    }

    [Fact]
    public void RepeatingDecimal_SellAll_LeavesNoRemainder()
    {
        // 1주 10원 + 2주 11원 = 32원 ÷ 3주 = 10.666… → 평균매수가 10.67
        var trades = new List<StockTrade>
        {
            Buy(1, new DateOnly(2026, 1, 5), 1, 10m),
            Buy(2, new DateOnly(2026, 1, 6), 2, 11m),
        };
        Assert.Equal(10.67m, StockCalculator.Calculate(trades, null, Kiwoom).AveragePrice);

        // 1주 12원에 매도: 매도분 매입금액 32 × 1/3 = 10.67 → 실현 1.33
        // 2주 12원에 매도(전부): 남은 매입금액 21.33을 통째로 뺀다 → 실현 2.67. 합계 4.00 = 판 돈 36 − 산 돈 32 (오차 없음)
        trades.Add(Sell(3, new DateOnly(2026, 1, 7), 1, 12m));
        trades.Add(Sell(4, new DateOnly(2026, 1, 8), 2, 12m));

        var result = StockCalculator.Calculate(trades, currentPrice: 15m, Kiwoom);

        Assert.Equal(4m, result.RealizedProfit);
        Assert.Equal(0m, result.Quantity);
        Assert.Equal(0m, result.AveragePrice);
        Assert.Equal(0m, result.CostBasis);
        Assert.Equal(0m, result.MarketValue);
        // 다 팔았으면 수익률은 의미가 없다
        Assert.Null(result.ReturnRate);
    }

    [Fact]
    public void FractionalShares_AreSupported()
    {
        // 0.5주 × 100.10원 = 50.05원. 평가금액 55원의 추정 수수료 0.008원·세금 0.11원은 원 미만이라 버림 → 평가손익 4.95원
        var result = StockCalculator.Calculate([Buy(1, new DateOnly(2026, 2, 2), 0.5m, 100.10m)], currentPrice: 110m, Kiwoom);

        Assert.Equal(0.5m, result.Quantity);
        Assert.Equal(100.10m, result.AveragePrice);
        Assert.Equal(55m, result.MarketValue);
        Assert.Equal(4.95m, result.UnrealizedProfit);
    }

    [Fact]
    public void SameDay_BuyThenSell_UsesInputOrder()
    {
        var day = new DateOnly(2026, 2, 3);

        // 먼저 입력한 매수(Id 1) → 나중에 입력한 매도(Id 2): 문제없음
        var ok = new[] { Sell(2, day, 3, 1_000m), Buy(1, day, 3, 900m) };
        Assert.Null(StockCalculator.FindOversell(ok));
        Assert.Equal(300m, StockCalculator.Calculate(ok, null, Kiwoom).RealizedProfit);

        // 매도를 먼저 입력했다면(Id가 더 작음) 그 순간 보유수량이 0이라 막힌다
        var wrong = new[] { Sell(1, day, 3, 1_000m), Buy(2, day, 3, 900m) };
        Assert.Equal(1, StockCalculator.FindOversell(wrong)?.Id);
    }

    [Fact]
    public void Oversell_IsFoundAndCalculateThrows()
    {
        // 3월 매수(Id 1)를 지웠다고 하면, 5월에 5주를 팔 때 보유수량은 4월 매수분 10주뿐 → 괜찮음.
        // 4월 매수(Id 2)까지 지우면 5월 매도가 보유 0주에서 5주를 파는 셈이 된다
        var afterDelete = MainScenario().Where(t => t.Id is not (1 or 2)).ToList();

        var oversell = StockCalculator.FindOversell(afterDelete);

        Assert.Equal(3, oversell?.Id);
        Assert.Throws<InvalidOperationException>(() => StockCalculator.Calculate(afterDelete, null, Kiwoom));
        Assert.Null(StockCalculator.FindOversell(MainScenario().Where(t => t.Id != 1)));
    }

    private static StockTrade Buy(int id, DateOnly date, decimal quantity, decimal price, decimal fee = 0) =>
        new() { Id = id, Date = date, Type = StockTradeType.Buy, Quantity = quantity, Price = price, Fee = fee };

    private static StockTrade Sell(int id, DateOnly date, decimal quantity, decimal price, decimal fee = 0, decimal tax = 0) =>
        new() { Id = id, Date = date, Type = StockTradeType.Sell, Quantity = quantity, Price = price, Fee = fee, Tax = tax };

    private static StockTrade Dividend(int id, DateOnly date, decimal amount, decimal tax = 0) =>
        new() { Id = id, Date = date, Type = StockTradeType.Dividend, Amount = amount, Tax = tax };
}
