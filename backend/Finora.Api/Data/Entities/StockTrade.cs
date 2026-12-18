namespace Finora.Api.Data.Entities;

// 주식 거래 종류 (결정 D31)
public enum StockTradeType
{
    Buy,
    Sell,
    Dividend,
}

// 주식 거래 한 건: 매수 / 매도 / 배당 (계획서 8장 StockTrades, 결정 D31). 사용자 소유 테이블
// 보유수량·평균매수가·손익은 여기에 저장하지 않고, 이 기록들을 StockCalculator로 계산한다 (거래를 고치거나 지워도 어긋나지 않게)
public class StockTrade
{
    public int Id { get; set; }

    public string UserId { get; set; } = null!;

    public int StockId { get; set; }

    // 탐색 속성 (Stock.Account 설명 참고). 계좌 잔액을 계산할 때 trade.Stock.AccountId로 "어느 증권 계좌의 거래인지" 찾는다
    public Stock Stock { get; set; } = null!;

    public DateOnly Date { get; set; }

    public StockTradeType Type { get; set; }

    // 매수·매도 수량. 소수 주(해외 소수점 거래)도 있어서 decimal, DB는 numeric(18,6). 배당이면 0
    public decimal Quantity { get; set; }

    // 매수·매도 주당 단가 (numeric(18,6)). 배당이면 0
    public decimal Price { get; set; }

    // 배당만: 세전 배당금 총액. 매수·매도이면 0 (매수·매도 금액은 수량 × 단가로 계산한다)
    public decimal Amount { get; set; }

    // 수수료 (매수·매도). 배당은 보통 0
    public decimal Fee { get; set; }

    // 세금: 매도는 증권거래세, 배당은 배당소득세
    public decimal Tax { get; set; }

    public string? Memo { get; set; }

    // 외화 종목의 거래 시점 환율 (1 외화 = ? 원). 예수금(원화)·가계부 배당 수입·원화 매입금액을 이 환율로 계산한다.
    // 원화 종목은 null (= 1로 계산). 나중에 환율이 바뀌어도 그때 실제로 바꾼 금액이 남도록 거래마다 저장한다 (결정 D31)
    public decimal? ExchangeRate { get; set; }

    // 배당을 가계부 수입(세후)으로 함께 기록했을 때 그 거래 (결정 D31). 매수·매도는 항상 null
    // 그 수입 거래는 계좌를 연결하지 않는다: 배당금은 이미 증권 계좌 예수금(NetAmount)에 들어가서, 계좌에도 더하면 두 번 센다
    public int? TransactionId { get; set; }

    public Transaction? Transaction { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}
