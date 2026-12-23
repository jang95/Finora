namespace Finora.Api.DTOs;

// 공용 시세 응답 (결정 D37). 모든 로그인 사용자가 같은 값을 받는다

// GET /api/securities?q= — 종목 검색 결과 한 줄. ClosePrice는 PriceDate의 종가(원)
public record SecurityResponse(string Code, string Name, string Market, decimal ClosePrice, DateOnly PriceDate);

// GET /api/exchange-rates/latest — 통화 하나의 환율 (1 외화 = Rate 원, 소수 넷째 자리까지)
public record ExchangeRateResponse(string Currency, DateOnly RateDate, decimal Rate);

// GET /api/market-data/status — 자동 갱신 상태. 인증키 값은 절대 넣지 않고 "설정됐는지"만 알려준다
// - StockPricesEnabled / ExchangeRatesEnabled: 키가 설정되어 자동 갱신이 도는지
// - LatestPriceDate / LatestRateDate: 저장된 가장 최근 종가 기준일·환율 날짜 (없으면 null)
// - SecurityCount: 저장된 종목 수
public record MarketDataStatusResponse(
    bool StockPricesEnabled,
    bool ExchangeRatesEnabled,
    DateOnly? LatestPriceDate,
    DateOnly? LatestRateDate,
    int SecurityCount);
