using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Finora.Api.Services.Ai;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Finora.Api.Tests;

// 로컬 AI 클라이언트(OllamaAiAnalysisClient)를 가짜 HTTP 처리기로 시험한다 (결정 D39).
// 실제 Ollama는 부르지 않는다 — 요청 본문 모양과 응답·오류 처리만 확인한다
public class OllamaAiAnalysisClientTests
{
    // 요청 본문을 기록하고 정해 둔 응답(또는 예외)을 돌려주는 처리기
    private class RecordingHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(Uri Uri, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!, body));
            return respond();
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Chat(string content, string doneReason = "stop") => $$"""
        { "model": "gemma4:12b", "created_at": "2026-12-21T00:00:00Z",
          "message": { "role": "assistant", "content": {{JsonSerializer.Serialize(content)}} },
          "done": true, "done_reason": "{{doneReason}}", "prompt_eval_count": 2100, "eval_count": 900 }
        """;

    private static (OllamaAiAnalysisClient Client, RecordingHandler Handler) Create(Func<HttpResponseMessage> respond, string baseUrl = "http://ollama.invalid:11434")
    {
        var handler = new RecordingHandler(respond);
        var options = Options.Create(new AiOptions { OllamaBaseUrl = baseUrl, OllamaModel = "gemma4:12b" });
        return (new OllamaAiAnalysisClient(new HttpClient(handler), options, NullLogger<OllamaAiAnalysisClient>.Instance), handler);
    }

    private static Task<AiCompletion> CallAsync(OllamaAiAnalysisClient client) =>
        client.CompleteAsync("시스템", "{\"targetMonth\":\"2026-11\"}", AiReportParser.Schema, CancellationToken.None);

    [Fact]
    public async Task SendsChatRequest_WithSchemaFormat_NoThinking_NoStream()
    {
        var (client, handler) = Create(() => Json(Chat("{\"summary\":\"요약\"}")));

        await CallAsync(client);

        var (uri, body) = Assert.Single(handler.Requests);
        Assert.Equal("http://ollama.invalid:11434/api/chat", uri.ToString());
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal("gemma4:12b", root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.False(root.GetProperty("think").GetBoolean());
        // format = AiReportParser.Schema 그대로
        Assert.Equal("object", root.GetProperty("format").GetProperty("type").GetString());
        Assert.True(root.GetProperty("format").GetProperty("properties").TryGetProperty("summary", out _));
        var options = root.GetProperty("options");
        Assert.Equal(0.3, options.GetProperty("temperature").GetDouble());
        Assert.Equal(8192, options.GetProperty("num_ctx").GetInt32());
        Assert.Equal(4096, options.GetProperty("num_predict").GetInt32());
        // 작은 묶음으로 읽어야 제한 시간 뒤 취소했을 때 Ollama가 빨리 멈춘다
        Assert.Equal(256, options.GetProperty("num_batch").GetInt32());
        var messages = root.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("시스템", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("{\"targetMonth\":\"2026-11\"}", messages[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task BaseUrlWithTrailingSlash_StillCallsApiChat()
    {
        var (client, handler) = Create(() => Json(Chat("{}")), "http://ollama.invalid:11434/");
        await CallAsync(client);
        Assert.Equal("http://ollama.invalid:11434/api/chat", handler.Requests[0].Uri.ToString());
    }

    [Theory]
    [InlineData("stop", "end_turn")]
    [InlineData("length", "max_tokens")]
    public async Task ReadsResponse_AndMapsDoneReason(string doneReason, string stopReason)
    {
        var (client, _) = Create(() => Json(Chat("{\"summary\":\"요약\"}", doneReason)));

        var completion = await CallAsync(client);

        Assert.Equal("{\"summary\":\"요약\"}", completion.Text);
        Assert.Equal(stopReason, completion.StopReason);
        Assert.Null(completion.RefusalCategory);
        Assert.Equal("gemma4:12b", completion.Model);
        Assert.Equal(2100, completion.InputTokens);
        Assert.Equal(900, completion.OutputTokens);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, AiClientFailure.Unreachable)]           // 모델 없음
    [InlineData(HttpStatusCode.InternalServerError, AiClientFailure.Unreachable)] // 서버 오류(메모리 부족 등)
    [InlineData(HttpStatusCode.BadRequest, AiClientFailure.Unavailable)]
    public async Task ErrorStatus_MapsToFailure(HttpStatusCode status, AiClientFailure failure)
    {
        var (client, _) = Create(() => Json("{\"error\":\"model 'gemma4:12b' not found\"}", status));

        var ex = await Assert.ThrowsAsync<AiClientException>(() => CallAsync(client));
        Assert.Equal(failure, ex.Failure);
    }

    [Fact]
    public async Task ConnectionRefused_IsUnreachable()
    {
        var (client, _) = Create(() => throw new HttpRequestException("Connection refused"));

        var ex = await Assert.ThrowsAsync<AiClientException>(() => CallAsync(client));
        Assert.Equal(AiClientFailure.Unreachable, ex.Failure);
    }

    [Fact]
    public async Task MalformedResponse_IsUnavailable()
    {
        var (client, _) = Create(() => Json("{\"done\": true}"));

        var ex = await Assert.ThrowsAsync<AiClientException>(() => CallAsync(client));
        Assert.Equal(AiClientFailure.Unavailable, ex.Failure);
    }

    // 취소 구분: 우리 토큰(제한 시간)이 취소됐으면 예외가 그대로 올라가고 AiReportService가 ai_timeout으로 처리한다.
    // 우리 토큰은 멀쩡한데 취소 예외가 나면 HttpClient 자체 시간 초과 → Timeout
    [Fact]
    public async Task Cancellation_OurTokenPropagates_OtherwiseTimeout()
    {
        var (client, _) = Create(() => throw new TaskCanceledException());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.CompleteAsync("시스템", "{}", AiReportParser.Schema, cancelled.Token));
        var ex = await Assert.ThrowsAsync<AiClientException>(() => CallAsync(client));
        Assert.Equal(AiClientFailure.Timeout, ex.Failure);
    }

    // 제한 시간이 지나 토큰이 취소되면 Ollama와의 연결을 실제로 끊는지 진짜 소켓으로 확인한다.
    // Ollama는 연결이 끊긴 것을 보고 계산을 멈춘다. 연결이 남아 있으면 Finora가 포기한 뒤에도 계속 계산한다
    [Fact]
    public async Task Cancellation_ClosesConnection_SoOllamaStops()
    {
        // TcpListener: 요청을 받기만 하고 답하지 않는 가짜 서버. 포트 0 = 비어 있는 포트를 알아서 고른다
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var client = new OllamaAiAnalysisClient(http,
            Options.Create(new AiOptions { OllamaBaseUrl = $"http://127.0.0.1:{port}" }), NullLogger<OllamaAiAnalysisClient>.Instance);
        using var cancel = new CancellationTokenSource();
        // 테스트가 영원히 기다리지 않게 하는 안전장치
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var call = client.CompleteAsync("시스템", "{}", AiReportParser.Schema, cancel.Token);
        using var connection = await server.AcceptTcpClientAsync(guard.Token);
        var stream = connection.GetStream();
        var buffer = new byte[8192];
        Assert.True(await stream.ReadAsync(buffer, guard.Token) > 0); // 요청이 도착했다

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        try
        {
            // 남은 요청 내용을 다 읽고 나면 0(상대가 연결을 닫음)이 온다. 안 닫혔으면 guard가 취소되어 테스트가 실패한다
            while (await stream.ReadAsync(buffer, guard.Token) > 0) { }
        }
        catch (IOException)
        {
            // 연결이 강제로 끊김(RST) — 이것도 끊긴 것이다
        }
    }
}
