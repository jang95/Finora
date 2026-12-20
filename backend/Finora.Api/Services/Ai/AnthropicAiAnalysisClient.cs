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

    // 답의 최대 길이(토큰). 분석 JSON은 보통 1~2천 토큰이라 넉넉히 둔다. 넘으면 잘린 JSON이 오므로 실패로 처리한다
    private const int MaxTokens = 4000;

    private readonly AnthropicClient? _client;
    private readonly ILogger<AnthropicAiAnalysisClient> _logger;

    public AnthropicAiAnalysisClient(IOptions<AiOptions> options, ILogger<AnthropicAiAnalysisClient> logger)
    {
        _logger = logger;
        // 키가 없으면 클라이언트를 만들지 않는다 (AiReportService가 먼저 503으로 막으므로 여기까지 오지 않는다)
        if (options.Value.HasApiKey)
        {
            _client = new AnthropicClient
            {
                // 키는 Options에서만 읽는다. 로그·응답·예외 문구 어디에도 넣지 않는다
                ApiKey = options.Value.AnthropicApiKey!,
                // 한 번 시도의 제한 시간. SDK 재시도를 포함하면 최대 몇 분이 걸릴 수 있다
                Timeout = TimeSpan.FromSeconds(90),
            };
        }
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
        // catch는 구체적인 예외부터 적는다. 앞의 catch가 먼저 맞으면 뒤는 보지 않는다
        catch (AnthropicRateLimitException ex)
        {
            throw Fail(AiClientFailure.Busy, ex);
        }
        catch (AnthropicOverloadedException ex)
        {
            throw Fail(AiClientFailure.Busy, ex);
        }
        catch (AnthropicUnauthorizedException ex)
        {
            throw Fail(AiClientFailure.Unauthorized, ex);
        }
        catch (Anthropic5xxException ex)
        {
            throw Fail(AiClientFailure.Unavailable, ex);
        }
        catch (AnthropicServiceException ex)
        {
            throw Fail(AiClientFailure.Unavailable, ex);
        }
        catch (AnthropicIOException ex)
        {
            throw Fail(AiClientFailure.Unavailable, ex);
        }
        // HttpClient 시간 초과는 TaskCanceledException으로 온다. 요청을 취소한 경우(cancellationToken)는 그대로 던진다
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw Fail(AiClientFailure.Timeout, ex);
        }
    }

    // 로그에는 예외 종류만 남긴다. 예외 메시지에 요청 내용이 섞일 수 있어 남기지 않고, 키는 원래 들어가지 않는다
    private AiClientException Fail(AiClientFailure failure, Exception ex)
    {
        _logger.LogWarning("Claude API 호출 실패: {Failure} ({ExceptionType})", failure, ex.GetType().Name);
        return new AiClientException(failure, $"Claude API 호출 실패: {failure}", ex);
    }
}
