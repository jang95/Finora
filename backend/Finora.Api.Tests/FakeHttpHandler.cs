using System.Net;
using System.Text;

namespace Finora.Api.Tests;

// 가짜 HTTP 처리기: HttpClient가 실제 인터넷으로 나가지 않고 여기서 정한 응답을 받는다 (결정 D37 — 테스트에서 실제 외부 호출 금지).
// HttpMessageHandler = HttpClient가 요청을 실제로 보내는 마지막 단계. 이것을 바꿔 끼우면 응답을 마음대로 흉내 낼 수 있다.
// Requests: 어떤 주소로 몇 번 불렀는지 확인용
public class FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<Uri> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!);
        return Task.FromResult(respond(request));
    }

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Text(string body, HttpStatusCode status) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };

    // 요청 주소의 쿼리 값 하나 (예: basDt)
    public static string? Query(HttpRequestMessage request, string name) =>
        System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query)[name];
}
