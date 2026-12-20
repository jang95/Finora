namespace Finora.Api.Services.MarketData;

// 시세 API 설정 (결정 D37). appsettings의 "MarketData" 묶음을 이 클래스 하나로 읽는다.
// Options 패턴: 설정 값(문자열 모음)을 C# 클래스로 묶어서 IOptions<MarketDataOptions>로 주입받는다.
//   Program.cs의 builder.Services.Configure<MarketDataOptions>(... GetSection("MarketData"))가 이름이 같은 속성에 값을 채운다.
//   configuration["MarketData:DataGoKrServiceKey"] 같은 문자열 키를 여기저기 흩어 쓰지 않아 오타가 줄고, 테스트에서 값을 바꾸기 쉽다.
//
// 인증키는 코드·appsettings·문서 어디에도 적지 않는다 (Public 저장소). 그래서 기본값이 null이다.
//   개발: User Secrets — dotnet user-secrets set "MarketData:DataGoKrServiceKey" "<키>" --project Finora.Api
//   운영: 환경 변수 MarketData__DataGoKrServiceKey, MarketData__KoreaEximAuthKey (compose.prod.yaml이 .env에서 넘긴다)
// 키가 없으면 그 갱신만 건너뛴다 (앱은 그대로 동작하고 시세는 직접 입력).
public class MarketDataOptions
{
    public const string SectionName = "MarketData";

    // 공공데이터포털(data.go.kr) 일반 인증키 — 금융위원회 주식시세·증권상품시세 두 서비스에 같이 쓴다. "Decoding" 키를 넣는다
    public string? DataGoKrServiceKey { get; set; }

    // 한국수출입은행 현재환율 API 인증키
    public string? KoreaEximAuthKey { get; set; }

    // 자동 갱신(MarketDataRefreshService)을 돌릴지. 테스트 서버는 false로 끈다 (실제 외부 호출 방지)
    public bool RefreshEnabled { get; set; } = true;

    public bool HasDataGoKrKey => !string.IsNullOrWhiteSpace(DataGoKrServiceKey);

    public bool HasKoreaEximKey => !string.IsNullOrWhiteSpace(KoreaEximAuthKey);
}
