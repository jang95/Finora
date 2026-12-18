namespace Finora.Api.Data.Entities;

// 종목 하나: 어느 증권 계좌에 담긴 어떤 주식 (계획서 8장 Stocks, 결정 D31). 사용자 소유 테이블 → Global Query Filter 적용
// 종목 정보를 사용자끼리 같이 쓰지 않고 각자 만든다. 공용 종목 정보는 시세 API가 생기는 Phase 11에서 검토한다.
// 보유수량·평균매수가·손익은 컬럼이 없다 → StockTrades를 StockCalculator로 계산한다
public class Stock
{
    public int Id { get; set; }

    public string UserId { get; set; } = null!;

    // 이 종목을 담은 증권 계좌 (Account.Type == Brokerage)
    public int AccountId { get; set; }

    // 탐색 속성: stock.Account.Name처럼 연결된 계좌를 따라갈 수 있다. 쿼리에서 쓰면 EF Core가 JOIN으로 바꾼다
    public Account Account { get; set; } = null!;

    public string Name { get; set; } = null!;

    // 종목코드 (예: 6자리 숫자). 선택. 시세 API를 붙일 때(Phase 11) 이 값으로 찾는다
    public string? Symbol { get; set; }

    // 거래 통화 (ISO 4217 세 글자: KRW, USD, JPY ...). 현재가·단가·수수료·세금·배당금은 이 통화로 적는다.
    // 거래가 생긴 뒤에는 바꿀 수 없다 (적어 둔 금액의 단위가 통째로 바뀌므로)
    public string Currency { get; set; } = "KRW";

    // 직접 입력한 현재가 (Currency 통화). 모르면 null (평가손익을 계산하지 않는다)
    public decimal? CurrentPrice { get; set; }

    // 외화 종목의 지금 환율 (1 외화 = ? 원). 평가금액을 원화로 바꿀 때 쓴다. 원화 종목은 항상 null
    public decimal? CurrentExchangeRate { get; set; }

    // 현재가를 마지막으로 바꾼 시각 (UTC). 화면에 "○○ 기준"으로 보여준다
    public DateTime? PriceUpdatedAt { get; set; }

    // 평가손익의 추정 매도 비용에 쓰는 비율(%). 기본값은 키움 잔고 화면 기준 (StockCalculator의 StockCostRates 설명 참고)
    public decimal FeeRate { get; set; }

    public decimal SellTaxRate { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}
