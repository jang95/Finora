namespace Finora.Api.Services.Ai;

// AI 분석 설정 (결정 D38, D39). appsettings의 "Ai" 묶음을 읽는다 (Options 패턴은 MarketDataOptions 설명 참고).
//
// 공급자(Provider) 고르기 (결정 D39):
//   "Ollama"(기본) — 집 서버에서 도는 로컬 모델(Gemma 4 12B). 무료이고 데이터가 집 밖으로 나가지 않는다.
//   "Anthropic"    — Claude API (결정 D38). 키가 있어야 한다. 지우지 않고 선택지로 남겨 둔다.
//   개발: appsettings / User Secrets "Ai:Provider", 운영: 환경 변수 Ai__Provider (compose.prod.yaml)
//
// API 키는 코드·appsettings·문서 어디에도 적지 않는다 (Public 저장소). 그래서 기본값이 null이다.
//   개발: User Secrets — dotnet user-secrets set "Ai:AnthropicApiKey" "<키>" --project Finora.Api
//   운영: 환경 변수 Ai__AnthropicApiKey (compose.prod.yaml이 .env에서 넘긴다)
// 고른 공급자의 설정이 없으면 AI 분석만 꺼진다 (POST는 503, 화면은 GET /api/ai/status의 configured=false를 보고 버튼을 숨긴다).
// 환경 변수 ANTHROPIC_API_KEY는 쓰지 않는다 — 설정 위치를 한 곳(이 Options)으로 모은다.
public class AiOptions
{
    public const string SectionName = "Ai";

    public const string OllamaProvider = "Ollama";
    public const string AnthropicProvider = "Anthropic";

    public string Provider { get; set; } = OllamaProvider;

    public string? AnthropicApiKey { get; set; }

    // Ollama 서버 주소. 개발 PC는 Ollama가 직접 깔린 localhost, 운영(compose.prod.yaml)은 같은 Docker 망의 http://ollama:11434
    // 주소는 비밀이 아니지만(내부망 이름) 서버 IP는 적지 않는다
    public string? OllamaBaseUrl { get; set; } = "http://localhost:11434";

    // Ollama 모델 이름. 서버에 미리 받아 둬야 한다 (ollama pull gemma4:12b, docs/operations.md)
    public string OllamaModel { get; set; } = "gemma4:12b";

    // 분석 한 번(입력 만들기 + AI 호출)의 제한 시간(분). CPU만 쓰는 서버에서 로컬 모델은 3~5분 넘게 걸릴 수 있어 넉넉히 둔다
    public int GenerateTimeoutMinutes { get; set; } = 15;

    // 사용자당 하루(한국 날짜) 분석 횟수. 실패한 요청도 비용(API 요금·서버 몇 분)이 들어 센다. 테스트에서 바꿀 수 있게 설정으로 둔다
    public int DailyLimitPerUser { get; set; } = 10;

    public bool HasApiKey => !string.IsNullOrWhiteSpace(AnthropicApiKey);

    // StringComparison.OrdinalIgnoreCase: 대소문자를 무시하고 비교한다 ("ollama"·"OLLAMA"도 같게 본다)
    public bool UsesAnthropic => string.Equals(Provider, AnthropicProvider, StringComparison.OrdinalIgnoreCase);

    public bool UsesOllama => string.Equals(Provider, OllamaProvider, StringComparison.OrdinalIgnoreCase);

    // Ollama 주소가 http(s)로 시작하는 올바른 주소면 true. out 매개변수: 결과(Uri)를 함께 돌려받는다
    public bool TryGetOllamaChatUri(out Uri chatUri)
    {
        chatUri = null!;
        if (string.IsNullOrWhiteSpace(OllamaBaseUrl)
            || !Uri.TryCreate(OllamaBaseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
            return false;
        chatUri = new Uri(baseUri, "api/chat");
        return true;
    }

    // 고른 공급자로 분석할 수 있는지 (모르는 Provider 값이면 false → AI 분석 꺼짐)
    public bool IsConfigured =>
        (UsesAnthropic && HasApiKey) || (UsesOllama && TryGetOllamaChatUri(out _));

    // 화면에 알려 주는 공급자 이름: "local"(집 서버) / "anthropic"(외부 Claude API)
    public string ProviderName => UsesAnthropic ? "anthropic" : "local";
}
