namespace Finora.Api.Data.Entities;

// 날짜별 환율 (계획서 8장 ExchangeRates, 결정 D37). Securities처럼 공용 테이블이다 (UserId 없음, 사용자는 읽기만).
// 출처: 한국수출입은행 현재환율 API의 매매기준율. 화면은 통화마다 가장 최근 값을 쓰지만,
// 거래 입력 창의 "그날 환율" 기본값에도 쓰려고 날짜별로 쌓아 둔다 (하루 통화 5개라 가볍다)
public class ExchangeRate
{
    public int Id { get; set; }

    // "USD", "JPY", "EUR", "CNY", "HKD" (Stock.Currency와 같은 세 글자)
    public string Currency { get; set; } = null!;

    // 환율 고시일 (한국 날짜)
    public DateOnly RateDate { get; set; }

    // 1 외화 = ? 원. 엔화처럼 100 단위로 고시되는 값은 100으로 나눠 1 단위로 저장한다
    public decimal Rate { get; set; }

    public DateTime UpdatedAt { get; set; }
}
