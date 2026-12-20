namespace Finora.Api.Services.Ai;

// AI 분석 설정 (결정 D38). appsettings의 "Ai" 묶음을 읽는다 (Options 패턴은 MarketDataOptions 설명 참고).
// API 키는 코드·appsettings·문서 어디에도 적지 않는다 (Public 저장소). 그래서 기본값이 null이다.
//   개발: User Secrets — dotnet user-secrets set "Ai:AnthropicApiKey" "<키>" --project Finora.Api
//   운영: 환경 변수 Ai__AnthropicApiKey (compose.prod.yaml이 .env에서 넘긴다)
// 키가 없으면 AI 분석만 꺼진다 (POST는 503, 화면은 GET /api/ai/status의 configured=false를 보고 버튼을 숨긴다).
// 환경 변수 ANTHROPIC_API_KEY는 쓰지 않는다 — 설정 위치를 한 곳(이 Options)으로 모은다.
public class AiOptions
{
    public const string SectionName = "Ai";

    public string? AnthropicApiKey { get; set; }

    // 사용자당 하루(한국 날짜) 분석 횟수. 실패한 요청도 API 비용이 들 수 있어 센다. 테스트에서 바꿀 수 있게 설정으로 둔다
    public int DailyLimitPerUser { get; set; } = 10;

    public bool HasApiKey => !string.IsNullOrWhiteSpace(AnthropicApiKey);
}
