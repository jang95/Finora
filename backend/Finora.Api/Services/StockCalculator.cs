using Finora.Api.Data.Entities;

namespace Finora.Api.Services;

// 평가손익을 계산할 때 쓰는 비율(%) (결정 D31). 지금 팔았다고 치고 낼 수수료·세금을 추정하는 데 쓴다.
// - FeeRate: 수수료율. 키움 잔고 화면은 0.015%로 계산해 보여준다
// - SellTaxRate: 매도 세금률 (증권거래세 + 농어촌특별세). 2026년 코스피·코스닥 모두 0.20%
public record StockCostRates(decimal FeeRate, decimal SellTaxRate);

// 종목 하나의 계산 결과 (결정 D31). 원화 기준, 금액은 소수 둘째 자리까지 반올림.
// 계산식은 키움증권 영웅문 도움말(키움주문 화면의 잔고 설명)과 같게 맞췄다.
// - Quantity: 보유수량
// - AveragePrice: 평균매수가 = 키움의 "매입가" (이동평균법: 매수 체결 때 직전 매입가와 평균, 매도 체결 때는 유지. 수수료 제외)
// - CostBasis: 보유분 매입금액 = 평균매수가 × 보유수량 (수수료 제외). 평가손익의 기준
// - RealizedProfit: 실현손익 누적 = 매도할 때마다 (매도금액 − 매도분 매입금액 − 매도분 매수 수수료 − 매도 수수료 − 세금)
// - DividendIncome: 받은 배당 누적 (세후 = 세전 배당금 − 배당소득세)
// - TotalFee / TotalTax: 낸 수수료·세금 합계 (매수·매도·배당 전체)
// 현재가를 알 때만 (모르면 null):
// - MarketValue: 평가금액 = 현재가 × 보유수량
// - EstimatedSellFee / EstimatedSellTax: 지금 다 판다고 치면 낼 수수료·세금 추정 (원 미만 버림)
// - UnrealizedProfit: 평가손익 = 평가금액 − 매입금액 − (보유분 매수 수수료 + 추정 매도 수수료 + 추정 매도 세금)
//   키움 식: (현재가 − 매입가) × 보유량 − (매수/매도시 수수료 + 매도시 세금)
// - ReturnRate: 수익률(%) = 평가손익 ÷ 매입금액 × 100 (키움 식과 같음)
public record StockCalculation(
    decimal Quantity,
    decimal AveragePrice,
    decimal CostBasis,
    decimal RealizedProfit,
    decimal DividendIncome,
    decimal TotalFee,
    decimal TotalTax,
    decimal? MarketValue,
    decimal? EstimatedSellFee,
    decimal? EstimatedSellTax,
    decimal? UnrealizedProfit,
    decimal? ReturnRate);

// 주식 계산 (보유수량·평균매수가·손익). DB를 쓰지 않는 순수 계산이라 단위 테스트로 바로 확인한다 (StockCalculatorTests).
// static class인 이유는 SavingCalculator 설명 참고. 금액은 모두 decimal (결정 D4).
//
// 이동평균법: 살 때마다 평균매수가가 다시 계산되고, 팔 때는 평균매수가가 바뀌지 않는다.
//   매수: 매입금액 += 수량 × 단가,  보유수량 += 수량,  평균매수가 = 매입금액 ÷ 보유수량
//   매도: 매도분 매입금액 = 매입금액 × (판 수량 ÷ 보유수량) → 매입금액과 보유수량에서 뺀다
// 평균매수가를 따로 들고 다니지 않고 "매입금액 합계"를 들고 다니는 이유: 평균매수가(예: 10,666.666…원)를 반올림한 값으로
// 다시 곱하면 오차가 쌓인다. 합계를 나누어 빼고, 다 팔면 남은 합계를 통째로 빼서 마지막에 정확히 0이 되게 한다.
//
// 매수 수수료는 평균매수가에 넣지 않고 따로 쌓아 두었다가(remainingBuyFee), 팔 때 판 비율만큼 실현손익에서 뺀다.
// → 평균매수가는 키움 "매입가"와 같고, 실현손익에는 실제로 낸 수수료가 모두 들어간다.
//   키움 실현손익 식: (매도체결가 − 매입가) × 매도체결량 − 매수/매도시 수수료 − 매도시 세금
//   키움은 매수 수수료를 수수료율로 추정하고, Finora는 실제로 적은 수수료를 나눠 쓴다. 수수료율이 같으면 결과도 같다.
//   보유분이 0이 되면 매입금액도 0이 되므로, 다 팔고 다시 사면 새로 산 가격이 매입가가 된다 (키움 잔고 화면과 같음).
public static class StockCalculator
{
    // trades: 종목 하나의 거래 전부 (순서는 상관없다 — 안에서 날짜, 같은 날이면 Id 순으로 정렬한다)
    // currentPrice: 직접 입력한 현재가. 모르면 null → 평가금액·평가손익·수익률도 null
    // rates: 평가손익에서 뺄 추정 매도 수수료·세금의 비율
    // estimateDecimals: 추정 매도 수수료·세금을 몇째 자리까지 남기고 버릴지. 원화는 0(원 미만 버림), 달러 같은 외화는 2(센트까지)
    // 보유수량보다 많이 파는 거래가 있으면 InvalidOperationException. 저장 전에 FindOversell로 먼저 막는다
    public static StockCalculation Calculate(IEnumerable<StockTrade> trades, decimal? currentPrice, StockCostRates rates, int estimateDecimals = 0)
    {
        decimal quantity = 0, cost = 0, remainingBuyFee = 0;
        decimal realized = 0, dividend = 0, totalFee = 0, totalTax = 0;

        foreach (var trade in Ordered(trades))
        {
            totalFee += trade.Fee;
            totalTax += trade.Tax;

            switch (trade.Type)
            {
                case StockTradeType.Buy:
                    quantity += trade.Quantity;
                    cost += Money(trade.Quantity * trade.Price);
                    remainingBuyFee += trade.Fee;
                    break;

                case StockTradeType.Sell:
                    if (trade.Quantity > quantity)
                    {
                        throw new InvalidOperationException($"보유수량({quantity})보다 많이 팔 수 없습니다. ({trade.Date})");
                    }

                    // 전부 팔면 남은 합계를 그대로 빼서 반올림 찌꺼기가 남지 않게 한다
                    var soldAll = trade.Quantity == quantity;
                    var costOut = soldAll ? cost : Money(cost * trade.Quantity / quantity);
                    var feeOut = soldAll ? remainingBuyFee : Money(remainingBuyFee * trade.Quantity / quantity);

                    var proceeds = Money(trade.Quantity * trade.Price);
                    realized += proceeds - costOut - feeOut - trade.Fee - trade.Tax;

                    quantity -= trade.Quantity;
                    cost -= costOut;
                    remainingBuyFee -= feeOut;
                    break;

                case StockTradeType.Dividend:
                    // 배당은 보유수량·매입금액을 바꾸지 않는다. 세후 금액만 쌓는다 (수수료가 있으면 그것도 뺀다. 보통 0)
                    dividend += trade.Amount - trade.Tax - trade.Fee;
                    break;
            }
        }

        // 0으로 나누기 방지: 보유수량이 0이면 평균매수가도 0
        var average = quantity == 0 ? 0 : Money(cost / quantity);

        decimal? marketValue = null, sellFee = null, sellTax = null, unrealized = null, returnRate = null;
        if (currentPrice is { } price)
        {
            marketValue = Money(quantity * price);
            // 추정치라 원 미만은 버린다 (Math.Floor). 실제 증권사 수수료 끝자리 처리와 몇 원 다를 수 있다
            sellFee = Floor(marketValue.Value * rates.FeeRate / 100, estimateDecimals);
            sellTax = Floor(marketValue.Value * rates.SellTaxRate / 100, estimateDecimals);
            unrealized = marketValue - cost - remainingBuyFee - sellFee - sellTax;
            // 수익률(%) = 평가손익 ÷ 매입금액 × 100. 매입금액이 0(다 팔았음)이면 의미가 없어서 null
            returnRate = cost == 0 ? null : Money(unrealized.Value / cost * 100);
        }

        return new StockCalculation(quantity, average, cost, realized, dividend, totalFee, totalTax, marketValue, sellFee, sellTax, unrealized, returnRate);
    }

    // 보유수량보다 많이 파는 첫 거래를 찾는다. 없으면 null.
    // 서비스가 거래를 저장·수정·삭제하기 전에 "바뀐 뒤의 거래 목록"으로 불러서 400으로 돌려준다.
    // (예: 3월 매수를 지우면 4월 매도가 보유수량보다 많아질 수 있다 — 삭제도 확인해야 하는 이유)
    public static StockTrade? FindOversell(IEnumerable<StockTrade> trades)
    {
        decimal quantity = 0;
        foreach (var trade in Ordered(trades))
        {
            if (trade.Type == StockTradeType.Buy)
            {
                quantity += trade.Quantity;
            }
            else if (trade.Type == StockTradeType.Sell)
            {
                if (trade.Quantity > quantity)
                {
                    return trade;
                }
                quantity -= trade.Quantity;
            }
        }
        return null;
    }

    // 거래 한 건으로 증권 계좌 현금(예수금)이 바뀐 금액. 매수는 나가고(−), 매도·배당은 들어온다(+)
    //   매수 −(수량 × 단가 + 수수료) / 매도 수량 × 단가 − 수수료 − 세금 / 배당 배당금 − 세금 − 수수료
    // switch 식: 값에 따라 결과 하나를 고른다 (TypeScript라면 switch 문 + return)
    public static decimal NetAmount(StockTrade trade) => trade.Type switch
    {
        StockTradeType.Buy => -(Money(trade.Quantity * trade.Price) + trade.Fee),
        StockTradeType.Sell => Money(trade.Quantity * trade.Price) - trade.Fee - trade.Tax,
        _ => trade.Amount - trade.Tax - trade.Fee,
    };

    // ---- 외화 종목 (결정 D31 ⑥) ----
    // 외화 거래는 거래마다 그때의 환율(ExchangeRate, 1 외화 = ? 원)을 저장한다. 원화 종목은 null → 1로 계산한다.

    // 거래 한 건으로 증권 계좌 예수금(원화)이 바뀐 금액 = 외화 금액(NetAmount) × 그 거래의 환율.
    // 증권 계좌 잔액(AccountService의 SQL)과 가계부 배당 수입이 이 값을 쓴다 (원화 종목은 NetAmount 그대로)
    // 원화 환산은 ToKrwTrade 한 곳에서만 한다 → 손익(ToKrw + Calculate)과 예수금·가계부가 1전도 어긋나지 않는다
    public static decimal NetAmountKrw(StockTrade trade) => NetAmount(ToKrwTrade(trade));

    // 거래를 원화로 바꾼 복사본. 이것을 Calculate에 넣으면 원화 기준 매입금액·실현손익·평가손익이 나온다.
    // 매입 때 환율과 팔 때 환율이 다르면 그 차이(환차익·환차손)가 손익에 들어간다 (키움 해외주식 "원화 환산" 손익과 같은 생각)
    public static IEnumerable<StockTrade> ToKrw(IEnumerable<StockTrade> trades) => trades.Select(ToKrwTrade);

    // 거래 한 건의 원화 환산 규칙 (증권사 체결 내역처럼 항목마다 따로 원화로 바꾼다):
    //   거래금액 = Money(Money(수량 × 단가) × 환율)   ← 외화 거래금액(센트까지)을 먼저 정한 뒤 원화로
    //   수수료·세금·배당금 = 각각 Money(금액 × 환율)
    // AccountService의 예수금 SQL도 같은 식이다. 원화 종목(환율 null)은 이미 소수 둘째 자리라 값이 그대로다
    private static StockTrade ToKrwTrade(StockTrade t)
    {
        var rate = t.ExchangeRate ?? 1;
        var grossKrw = Money(Money(t.Quantity * t.Price) * rate);
        return new StockTrade
        {
            Id = t.Id, StockId = t.StockId, Date = t.Date, Type = t.Type, Quantity = t.Quantity,
            // Calculate·NetAmount는 거래금액을 Money(수량 × 단가)로 다시 구한다. 단가를 "원화 거래금액 ÷ 수량"으로 두면
            // 그 곱이 원화 거래금액과 10^-20 정도밖에 차이 나지 않아서, 반올림하면 정확히 grossKrw가 된다 (decimal은 유효숫자 28자리)
            Price = t.Quantity == 0 ? 0 : grossKrw / t.Quantity,
            Amount = Money(t.Amount * rate),
            Fee = Money(t.Fee * rate),
            Tax = Money(t.Tax * rate),
        };
    }

    // 같은 날 거래는 입력한 순서(Id)대로. 같은 날 사고 팔았을 때 "산 다음 판 것"으로 계산된다
    private static IEnumerable<StockTrade> Ordered(IEnumerable<StockTrade> trades) =>
        trades.OrderBy(t => t.Date).ThenBy(t => t.Id);

    // 소수 둘째 자리 반올림 (DB numeric(18,2)과 같은 자리). AwayFromZero = 우리가 아는 사사오입.
    // C#의 Math.Round 기본값은 "은행가 반올림"(0.125 → 0.12, 짝수 쪽으로)이라 명시한다
    private static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    // decimals째 자리 아래를 버린다. 12.349 (2) → 12.34, 1234.9 (0) → 1234
    private static decimal Floor(decimal value, int decimals)
    {
        var scale = decimals switch { 0 => 1m, 1 => 10m, _ => 100m };
        return Math.Floor(value * scale) / scale;
    }
}
