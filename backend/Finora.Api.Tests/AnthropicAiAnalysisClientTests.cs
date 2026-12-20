using System.Net;
using System.Text;
using System.Text.Json;
using Finora.Api.Services.Ai;
using Microsoft.Extensions.Logging.Abstractions;

namespace Finora.Api.Tests;

// 실제 SDK 클라이언트(AnthropicAiAnalysisClient)를 가짜 HTTP 처리기로 시험한다 (결정 D38).
// 인터넷으로 나가지 않고, SDK가 만든 요청 본문·헤더와 응답·오류 처리만 확인한다
public class AnthropicAiAnalysisClientTests
{
    // 요청을 기록하고 정해 둔 응답을 돌려주는 처리기 (FakeHttpHandler와 같은 방식 + 본문·헤더 기록)
    private class RecordingHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request, content));
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static string Message(string text, string stopReason = "end_turn", string stopDetails = "null") => $$"""
        { "id": "msg_test", "type": "message", "role": "assistant", "model": "claude-opus-5-5",
          "content": [ { "type": "text", "text": {{JsonSerializer.Serialize(text)}} } ],
          "stop_reason": "{{stopReason}}", "stop_sequence": null, "stop_details": {{stopDetails}},
          "usage": { "input_tokens": 1234, "output_tokens": 567 } }
        """;

    private static (AnthropicAiAnalysisClient Client, RecordingHandler Handler) Create(HttpStatusCode status, string body)
    {
        var handler = new RecordingHandler(status, body);
        // maxRetries 0: 오류 응답을 SDK가 재시도하며 기다리지 않게 한다 (운영은 1)
        var client = new AnthropicAiAnalysisClient(
            new AiOptions { AnthropicApiKey = "test-key-not-real" }, NullLogger<AnthropicAiAnalysisClient>.Instance, new HttpClient(handler), maxRetries: 0);
        return (client, handler);
    }

    private static Task<AiCompletion> CallAsync(AnthropicAiAnalysisClient client) =>
        client.CompleteAsync("시스템", "{\"targetMonth\":\"2026-11\"}", AiReportParser.Schema, CancellationToken.None);

    [Fact]
    public async Task Request_UsesModelFallbackEffortAndJsonSchema_WithoutThinkingOrSampling()
    {
        var (client, handler) = Create(HttpStatusCode.OK, Message("{}"));

        await CallAsync(client);

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.EndsWith("/v1/messages", request.RequestUri!.AbsolutePath);
        Assert.Contains("server-side-fallback-2026-07-01", string.Join(",", request.Headers.GetValues("anthropic-beta")));
        // 키는 인증 헤더로만 간다 (본문에는 없다). 이 SDK 버전은 API 키를 Authorization: Bearer로 보낸다
        Assert.Equal("test-key-not-real", request.Headers.Authorization?.Parameter);
        Assert.DoesNotContain("test-key-not-real", body);

        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal("claude-opus-5-5", root.GetProperty("model").GetString());
        Assert.Equal(AnthropicAiAnalysisClient.MaxTokens, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal("default", root.GetProperty("fallbacks").GetString());
        Assert.Equal("medium", root.GetProperty("output_config").GetProperty("effort").GetString());
        var format = root.GetProperty("output_config").GetProperty("format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.Equal("object", format.GetProperty("schema").GetProperty("type").GetString());
        Assert.Equal("시스템", root.GetProperty("system").GetString());
        Assert.Equal("user", root.GetProperty("messages")[0].GetProperty("role").GetString());
        foreach (var name in new[] { "thinking", "temperature", "top_p", "top_k" })
            Assert.False(root.TryGetProperty(name, out _), $"{name}는 보내지 않는다");
    }

    [Fact]
    public async Task Response_ReturnsTextStopReasonModelAndUsage()
    {
        var (client, _) = Create(HttpStatusCode.OK, Message("{\"summary\":\"요약\"}"));

        var completion = await CallAsync(client);

        Assert.Equal("{\"summary\":\"요약\"}", completion.Text);
        Assert.Equal("end_turn", completion.StopReason);
        Assert.Equal("claude-opus-5-5", completion.Model);
        Assert.Equal(1234, completion.InputTokens);
        Assert.Equal(567, completion.OutputTokens);
    }

    [Fact]
    public async Task Refusal_ReturnsStopReasonAndCategory()
    {
        var (client, _) = Create(HttpStatusCode.OK,
            Message("", "refusal", """{ "type": "refusal", "category": "cyber", "explanation": "설명" }"""));

        var completion = await CallAsync(client);

        Assert.Equal("refusal", completion.StopReason);
        Assert.Equal("cyber", completion.RefusalCategory);
    }

    [Fact]
    public async Task MaxTokens_ReturnsStopReason()
    {
        var (client, _) = Create(HttpStatusCode.OK, Message("{\"summary\": \"잘", "max_tokens"));

        Assert.Equal("max_tokens", (await CallAsync(client)).StopReason);
    }

    // HTTP 오류 → Finora 실패 종류. 결제·권한·키는 관리자 문제, 한도·과부하는 잠시 후, 시간 초과, 그 밖은 사용 불가
    [Theory]
    [InlineData(401, "authentication_error", AiClientFailure.Unauthorized)]
    [InlineData(402, "billing_error", AiClientFailure.Unauthorized)]
    [InlineData(403, "permission_error", AiClientFailure.Unauthorized)]
    [InlineData(408, "timeout_error", AiClientFailure.Timeout)]
    [InlineData(429, "rate_limit_error", AiClientFailure.Busy)]
    [InlineData(500, "api_error", AiClientFailure.Unavailable)]
    [InlineData(503, "api_error", AiClientFailure.Busy)]
    [InlineData(504, "timeout_error", AiClientFailure.Timeout)]
    [InlineData(529, "overloaded_error", AiClientFailure.Busy)]
    public async Task HttpErrors_MapToFailure(int status, string errorType, AiClientFailure expected)
    {
        var (client, _) = Create((HttpStatusCode)status,
            $$"""{ "type": "error", "error": { "type": "{{errorType}}", "message": "테스트 오류" } }""");

        var ex = await Assert.ThrowsAsync<AiClientException>(() => CallAsync(client));

        Assert.Equal(expected, ex.Failure);
    }

    [Theory]
    [InlineData("이건 JSON이 아님")]
    [InlineData("{ \"type\": \"message\" ")]
    public async Task InvalidResponseJson_MapsToUnavailable(string body)
    {
        var (client, _) = Create(HttpStatusCode.OK, body);

        var ex = await Assert.ThrowsAsync<AiClientException>(() => CallAsync(client));

        Assert.Equal(AiClientFailure.Unavailable, ex.Failure);
    }
}
