using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Finora.Api.Services.Ai;

// 집 서버의 로컬 AI(Ollama + Gemma 4 12B)를 부르는 구현 (결정 D39). 기본 공급자다.
// Ollama = 내 컴퓨터에서 AI 모델을 돌려 주는 프로그램. HTTP API(POST /api/chat)로 부른다 — 데이터가 집 밖으로 나가지 않는다.
//
// HttpClient는 생성자로 받는다: Program.cs의 AddHttpClient<OllamaAiAnalysisClient>가 IHttpClientFactory로 만들어 넣어 준다
//   (typed HttpClient. 연결 재사용·정리는 IHttpClientFactory가 맡는다 — DataGoKrClient 설명 참고).
//   HttpClient의 기본 제한 시간(100초)은 꺼 둔다(InfiniteTimeSpan, Program.cs). CPU만으로 답을 만들면 몇 분이 걸리므로
//   제한 시간은 호출하는 쪽(AiReportService)이 넘기는 CancellationToken(Ai:GenerateTimeoutMinutes) 하나로만 정한다.
public sealed class OllamaAiAnalysisClient(HttpClient http, IOptions<AiOptions> options, ILogger<OllamaAiAnalysisClient> logger)
    : IAiAnalysisClient
{
    public async Task<AiCompletion> CompleteAsync(
        string systemPrompt, string userContent, IReadOnlyDictionary<string, JsonElement> schema, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.TryGetOllamaChatUri(out var chatUri))
            throw new AiClientException(AiClientFailure.Unauthorized, "Ollama 주소가 설정되지 않았습니다.");

        // 요청 본문 (시험에서 실제로 동작한 모양, 결정 D39)
        // - stream: false → 답을 조각으로 나눠 받지 않고 다 만든 뒤 한 번에 받는다
        // - think: false → 답하기 전 "생각" 단계를 끈다 (CPU에서 시간만 더 든다)
        // - format: JSON Schema → 답을 이 모양의 JSON으로만 만들게 한다 (구조화 출력. Claude의 OutputConfig.Format과 같은 역할)
        // - options: temperature(무작위성, 낮을수록 일정한 답 — 돈 계산이 아니라 AI 설정값이라 double), num_ctx(읽을 수 있는 길이), num_predict(답 최대 길이)
        // - options.num_batch: 입력을 한 번에 몇 토큰씩 묶어 읽을지. 제한 시간이 지나면 토큰 취소 → 연결 끊김 → Ollama가 계산을 멈추는데,
        //   읽던 묶음은 끝까지 읽고 나서야 멈춘다. 묶음이 크면(실측 1024) 느린 서버에서 취소한 뒤에도 한참 CPU를 쓴다.
        //   256으로 줄이면 훨씬 빨리 멈추고, 답을 쓰는 속도는 그대로다
        var body = new
        {
            model = settings.OllamaModel,
            stream = false,
            think = false,
            format = schema,
            options = new { temperature = 0.3, num_ctx = 8192, num_predict = 4096, num_batch = 256 },
            messages = new[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userContent },
            },
        };

        HttpResponseMessage response;
        try
        {
            // JsonContent.Create: 객체를 JSON 본문으로 바꿔 보낸다 (Content-Type: application/json)
            response = await http.PostAsync(chatUri, JsonContent.Create(body), cancellationToken);
        }
        // 서버가 꺼져 있음(연결 거부)·주소를 찾을 수 없음
        catch (HttpRequestException ex)
        {
            throw Fail(AiClientFailure.Unreachable, ex);
        }
        // 우리가 넘긴 토큰이 취소된 게 아닌데 취소됐다 = HttpClient 자체 시간 초과
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw Fail(AiClientFailure.Timeout, ex);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                // 모델을 아직 받지 않았다. 관리자가 할 일을 로그에 남긴다 (모델 이름은 설정값이라 남겨도 된다. 사용자 데이터는 없다)
                logger.LogError("Ollama에 모델 {Model}이(가) 없습니다. 서버에서 'ollama pull {Model}'을 실행하세요.", settings.OllamaModel, settings.OllamaModel);
                throw new AiClientException(AiClientFailure.Unreachable, "Ollama 모델이 없습니다.");
            }
            if ((int)response.StatusCode >= 500)
            {
                // 메모리 부족 등 서버 쪽 오류. 응답 본문은 남기지 않는다 (요청 내용이 섞일 수 있다)
                logger.LogWarning("Ollama 서버 오류: {Status}", (int)response.StatusCode);
                throw new AiClientException(AiClientFailure.Unreachable, "Ollama 서버 오류");
            }
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Ollama 요청 실패: {Status}", (int)response.StatusCode);
                throw new AiClientException(AiClientFailure.Unavailable, "Ollama 요청 실패");
            }

            string json;
            try
            {
                json = await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                throw Fail(AiClientFailure.Unreachable, ex);
            }
            return Read(json);
        }
    }

    // Ollama 응답 → AiCompletion.
    // { "model": "...", "message": { "content": "<JSON 문자열>" }, "done_reason": "stop" | "length", "prompt_eval_count": n, "eval_count": n }
    // done_reason을 Claude와 같은 이름으로 바꿔서 AiReportService가 공급자를 몰라도 되게 한다: stop → end_turn, length → max_tokens
    private AiCompletion Read(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var text = root.GetProperty("message").GetProperty("content").GetString() ?? "";
            var doneReason = root.TryGetProperty("done_reason", out var reason) && reason.ValueKind == JsonValueKind.String
                ? reason.GetString()
                : null;
            var stopReason = doneReason switch
            {
                "stop" => "end_turn",
                "length" => "max_tokens",
                _ => doneReason,
            };
            var model = root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String
                ? m.GetString()!
                : options.Value.OllamaModel;
            return new AiCompletion(text, stopReason, null, model, Count(root, "prompt_eval_count"), Count(root, "eval_count"));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // 응답 모양이 예상과 다름. 내용은 로그에 남기지 않는다 (길이만)
            logger.LogWarning("Ollama 응답을 읽지 못함 (length {Length})", json.Length);
            throw new AiClientException(AiClientFailure.Unavailable, "Ollama 응답 형식 오류", ex);
        }

        static int Count(JsonElement root, string name) =>
            root.TryGetProperty(name, out var value) && value.TryGetInt32(out var count) ? count : 0;
    }

    // 로그에는 실패 종류·예외 종류만 남긴다 (Anthropic 클라이언트와 같은 규칙)
    private AiClientException Fail(AiClientFailure failure, Exception ex)
    {
        logger.LogWarning("Ollama 호출 실패: {Failure} ({ExceptionType})", failure, ex.GetType().Name);
        return new AiClientException(failure, $"Ollama 호출 실패: {failure}", ex);
    }
}
