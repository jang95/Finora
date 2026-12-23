namespace Finora.Api.Data.Entities;

// 국내 상장 종목 하나와 그 전일 종가 (계획서 8장 Securities, 결정 D37).
// 공용 테이블: 사용자 소유가 아니라 UserId·Global Query Filter가 없다. 모든 사용자가 같은 값을 읽기만 하고,
// 값은 서버의 자동 갱신(MarketDataRefreshService)만 쓴다. 출처: 금융위원회 주식시세·증권상품시세 (공공데이터포털)
public class Security
{
    public int Id { get; set; }

    // 6자리 단축코드 (예: 005930). 고유. 사용자 종목(Stock.Symbol)이 이 값으로 연결된다
    public string Code { get; set; } = null!;

    // 국제 증권 식별번호 (12자리). 응답에 없거나 형식이 틀리면 null
    public string? Isin { get; set; }

    public string Name { get; set; } = null!;

    // "KOSPI" / "KOSDAQ" / "KONEX" / "ETF"
    public string Market { get; set; } = null!;

    // 종가 (원). 어느 날의 값인지는 PriceDate
    public decimal ClosePrice { get; set; }

    // 종가의 기준일 (그 거래일, 한국 날짜)
    public DateOnly PriceDate { get; set; }

    // 서버가 마지막으로 받아 저장한 시각 (UTC)
    public DateTime UpdatedAt { get; set; }
}
