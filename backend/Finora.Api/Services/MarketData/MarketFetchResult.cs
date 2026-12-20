namespace Finora.Api.Services.MarketData;

// 외부 API 호출 결과. 실패(잘못된 키, 한도 초과, 이상한 응답)를 예외로 던지지 않고 이 값으로 돌려준다.
// 갱신 서비스는 실패해도 멈추지 않고 로그만 남긴 뒤 다음 시간에 다시 시도한다.
// Error에는 인증키·주소를 넣지 않는다 (로그에 그대로 남기 때문)
public record MarketFetchResult<T>(T? Value, string? Error)
{
    public bool Success => Error is null;

    public static MarketFetchResult<T> Ok(T value) => new(value, null);

    public static MarketFetchResult<T> Fail(string error) => new(default, error);
}

// 종목 하나의 종가 (DataGoKrClient가 응답에서 꺼내 검사한 값)
public record SecurityQuote(string Code, string? Isin, string Name, string Market, decimal ClosePrice, DateOnly PriceDate);

// 통화 하나의 환율 (1 외화 = Rate 원)
public record ExchangeRateQuote(string Currency, DateOnly RateDate, decimal Rate);
