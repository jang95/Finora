using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.Options;

namespace Finora.Api.Services.Ai;

// 실제 Claude API를 부르는 구현 (결정 D38). 공식 C# SDK(NuGet 패키지 Anthropic)를 쓴다 — HTTP 요청을 직접 만들지 않는다.
//
// SDK 클라이언트(AnthropicClient): API 주소·인증 헤더·JSON 변환·재시도(기본 2회, 429·5xx 등)를 대신 해 주는 객체.
//   안에 HttpClient를 갖고 있어서 요청마다 새로 만들지 않고 앱 전체에서 하나를 같이 쓴다 → Program.cs에서 AddSingleton으로 등록.
//   SDK가 이미 재시도하므로 여기서 재시도 반복문을 또 만들지 않는다 (비용이 두 배로 들 수 있다).
//
// beta 경로(client.Beta.Messages)를 쓰는 이유: 거절 시 서버가 다른 모델로 다시 시도하는 기능(server-side fallback)이
//   beta 기능이라 Betas 목록에 이름을 넣어야 한다. 그래서 using도 Anthropic.Models.Beta.Messages만 쓴다
//   (일반 Anthropic.Models.Messages도 같이 쓰면 MessageCreateParams 같은 이름이 겹쳐 컴파일 오류 CS0104가 난다).
public sealed class AnthropicAiAnalysisClient : IAiAnalysisClient
{
    // 모델 ID는 날짜가 붙지 않은 이 문자열 그대로 쓴다
    public const string Model = "claude-opus-5-5";

    // 답의 최대 길이(토큰). 이 모델은 답하기 전 생각(thinking)을 끌 수 없고 그 토큰도 이 한도에 들어간다.
    // 한글 답(분석 JSON 1~2천 토큰)에 생각 몫까지 넉넉히 둔다. 넘으면 잘린 JSON이 오므로 실패로 처리한다
    // (한도는 "최대"일 뿐이고 비용은 실제로 쓴 토큰만큼만 든다)
    public const int MaxTokens = 16000;

    // 한 번 시도의 제한 시간과 SDK 재시도 횟수.
    // SDK는 시간 초과·429·5xx를 재시도하고, 시도마다 비용이 들 수 있어 재시도는 1번(최대 2번 시도)만 둔다.
    // 4분 × 2번 = 8분 + 대기 → 분석 제한 시간(Ai:GenerateTimeoutMinutes, 기본 15분)이 이보다 길어야 SDK가 먼저 끝난다
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromMinutes(4);
    public const int DefaultMaxRetries = 1;

    private readonly AnthropicClient? _client;
    private readonly ILogger<AnthropicAiAnalysisClient> _logger;

    // DI(Program.cs)가 쓰는 생성자
    public AnthropicAiAnalysisClient(IOptions<AiOptions> options, ILogger<AnthropicAiAnalysisClient> logger)
        : this(options.Value, logger, httpClient: null, DefaultMaxRetries)
    {
    }

    // 테스트용 생성자: 가짜 HttpClient(FakeHttpHandler)를 넣어 실제 인터넷으로 나가지 않게 한다.
    // internal: 이 프로젝트와 InternalsVisibleTo로 허락한 테스트 프로젝트만 쓸 수 있다 (DI는 public 생성자만 본다)
    internal AnthropicAiAnalysisClient(AiOptions options, ILogger<AnthropicAiAnalysisClient> logger, HttpClient? httpClient, int maxRetries)
    {
        _logger = logger;
        // 키가 없으면 클라이언트를 만들지 않는다 (AiReportService가 먼저 503으로 막으므로 여기까지 오지 않는다)
        if (!options.HasApiKey) return;
        // 키는 Options에서만 읽는다. 로그·응답·예외 문구 어디에도 넣지 않는다
        _client = httpClient is null
            ? new AnthropicClient { ApiKey = options.AnthropicApiKey!, Timeout = AttemptTimeout, MaxRetries = maxRetries }
            : new AnthropicClient { ApiKey = options.AnthropicApiKey!, Timeout = AttemptTimeout, MaxRetries = maxRetries, HttpClient = httpClient };
    }

    public async Task<AiCompletion> CompleteAsync(
        string systemPrompt, string userContent, IReadOnlyDictionary<string, JsonElement> schema, CancellationToken cancellationToken)
    {
        var client = _client ?? throw new AiClientException(AiClientFailure.Unauthorized, "AI API 키가 설정되지 않았습니다.");

        var parameters = new MessageCreateParams
        {
            Model = Model,
            MaxTokens = MaxTokens,
            // server-side fallback: 이 모델이 정책상 답을 거절하면 서버가 기본 대체 모델로 한 번 더 시도한다
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            // 생각(thinking) 설정은 보내지 않는다 — 이 모델은 항상 스스로 판단(adaptive)한다.
            // temperature 같은 무작위성 설정도 보내지 않는다.
            OutputConfig = new BetaOutputConfig
            {
                // 노력 정도: 월간 분석에는 중간이면 충분하다 (높이면 느려지고 비싸진다)
                Effort = Effort.Medium,
                // 구조화 출력(structured output): 답을 자유 문장이 아니라 "이 JSON Schema에 맞는 JSON"으로만 받는다.
                //   서버가 모양(필드 이름·타입)을 지켜 주므로 파싱이 안정적이다. 글자 수 같은 세부 제한은 Finora가 다시 검사한다(AiReportParser)
                Format = new BetaJsonOutputFormat { Schema = schema.ToDictionary() },
            },
            System = systemPrompt,
            // 사용자 메시지 하나만 보낸다. 답의 앞부분을 미리 채워 보내는 방식(prefill)은 이 모델에서 오류(400)라 쓰지 않는다
            Messages = [new BetaUserMessageParam { Content = userContent }],
        };

        try
        {
            var message = await client.Beta.Messages.Create(parameters, cancellationToken);

            // 답의 content는 여러 블록일 수 있다. 텍스트 블록만 이어 붙인다
            var text = new StringBuilder();
            foreach (var block in message.Content)
            {
                if (block.TryPickText(out var textBlock))
                    text.Append(textBlock.Text);
            }

            // 거절이면 StopDetails에 분류(Category)가 온다. 분류 이름만 쓰고 설명 문장(Explanation)은 쓰지 않는다
            // ApiEnum.Raw(): SDK가 모르는 새 값이 와도 깨지지 않게, 서버가 보낸 문자열 그대로 꺼낸다
            var refusalCategory = message.StopDetails?.Category?.Raw();

            return new AiCompletion(
                text.ToString(),
                message.StopReason?.Raw(),
                refusalCategory,
                message.Model.Raw(),
                (int)message.Usage.InputTokens,
                (int)message.Usage.OutputTokens);
        }
        // when (조건): 조건이 참일 때만 이 catch가 예외를 잡는다. 분류할 수 없는 예외(요청 취소 등)는 그대로 위로 올라간다
        catch (Exception ex) when (Classify(ex, cancellationToken) is { } failure)
        {
            throw Fail(failure, ex);
        }
    }

    // SDK 예외 → Finora의 실패 종류. switch 식의 type pattern은 위에서부터 맞춰 보므로 구체적인(하위) 클래스를 먼저 적는다.
    // 예) AnthropicOverloadedException·AnthropicServiceUnavailableException·AnthropicGatewayTimeoutException은
    //     Anthropic5xxException의 하위 클래스라 5xx보다 앞에 둬야 한다. 순서가 틀려 절대 맞을 수 없는 줄이 생기면 컴파일 오류(CS8510)가 난다.
    // JsonException: SDK가 응답 JSON을 읽다 실패한 경우. 메시지에 응답 내용이 섞일 수 있어 여기서 잡아 종류만 로그에 남긴다
    internal static AiClientFailure? Classify(Exception ex, CancellationToken cancellationToken) => ex switch
    {
        // 결제·권한·키 문제 (사용 한도 초과는 429의 하위 클래스라 RateLimit보다 먼저) → 관리자가 고쳐야 한다
        Anthropic.Models.AnthropicEnforcedSpendLimitReachedException or AnthropicPaymentRequiredException
            or AnthropicForbiddenException or AnthropicUnauthorizedException => AiClientFailure.Unauthorized,
        // 요청 한도·과부하·일시 중단 → 잠시 후 다시
        AnthropicRateLimitException or AnthropicOverloadedException or AnthropicServiceUnavailableException => AiClientFailure.Busy,
        // 시간 초과 (서버 쪽 408·504, HttpClient 시간 초과는 TaskCanceledException. 요청을 취소한 경우는 제외)
        AnthropicGatewayTimeoutException or AnthropicRequestTimeoutException => AiClientFailure.Timeout,
        TaskCanceledException when !cancellationToken.IsCancellationRequested => AiClientFailure.Timeout,
        // 그 밖의 5xx·API 오류·네트워크·응답 읽기 실패
        Anthropic5xxException or AnthropicServiceException or AnthropicIOException or AnthropicException or JsonException => AiClientFailure.Unavailable,
        _ => null,
    };

    // 로그에는 예외 종류만 남긴다. 예외 메시지에 요청·응답 내용이 섞일 수 있어 남기지 않고, 키는 원래 들어가지 않는다
    private AiClientException Fail(AiClientFailure failure, Exception ex)
    {
        _logger.LogWarning("Claude API 호출 실패: {Failure} ({ExceptionType})", failure, ex.GetType().Name);
        return new AiClientException(failure, $"Claude API 호출 실패: {failure}", ex);
    }
}
