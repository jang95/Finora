using Finora.Api.DTOs;
using Finora.Api.Services.Ai;
using Microsoft.AspNetCore.Mvc;

namespace Finora.Api.Controllers;

// AI 월간 분석 API (결정 D38, D39). 로그인해야 호출할 수 있다 (fallback policy). 규칙은 AiReportService.
[ApiController]
[Route("api/ai")]
public class AiController(AiReportService ai) : ControllerBase
{
    // GET /api/ai/status — 키 설정 여부·동의 여부·오늘 쓴 횟수
    [HttpGet("status")]
    public Task<AiStatusResponse> GetStatus(CancellationToken cancellationToken) => ai.GetStatusAsync(cancellationToken);

    // GET /api/ai/consent — 내 동의 상태
    [HttpGet("consent")]
    public Task<AiConsentResponse> GetConsent(CancellationToken cancellationToken) => ai.GetConsentAsync(cancellationToken);

    // PUT /api/ai/consent { "enabled": true | false } — 끄면 저장된 AI 분석이 모두 지워진다
    [HttpPut("consent")]
    public Task<AiConsentResponse> SetConsent([FromBody] UpdateAiConsentRequest request, CancellationToken cancellationToken) =>
        ai.SetConsentAsync(request.Enabled!.Value, cancellationToken);

    // GET /api/ai/reports/2026/11 — 그 달의 분석 상태와 마지막 성공 결과. 없으면 404 (화면은 "AI 분석 만들기" 버튼을 보여준다)
    // {year:int}: 주소의 이 부분이 숫자일 때만 맞는다 (route constraint). 숫자가 아니면 이 주소가 아니라 404
    [HttpGet("reports/{year:int}/{month:int}")]
    public async Task<ActionResult<AiReportResponse>> GetReport(int year, int month, CancellationToken cancellationToken)
    {
        var result = await ai.GetReportAsync(year, month, cancellationToken);
        if (result.IsNotFound) return NotFound();
        return result.Value!;
    }

    // POST /api/ai/reports/2026/11 — 분석 요청(이미 있으면 다시 만들어 덮어쓴다). 본문 없음
    // 결정 D39: 분석은 뒤에서 몇 분 동안 만들어지므로 기다리지 않고 바로 202 Accepted로 답한다.
    //   202 Accepted = "요청을 받았고 처리는 나중에 끝난다"는 뜻의 상태 코드 (200은 "지금 끝났다").
    //   본문은 status가 "generating"인 AiReportResponse. 화면은 GET을 몇 초마다 불러 completed/failed가 될 때까지 확인한다
    [HttpPost("reports/{year:int}/{month:int}")]
    public async Task<ActionResult<AiReportResponse>> Generate(int year, int month, CancellationToken cancellationToken)
    {
        var result = await ai.RequestAsync(year, month, cancellationToken);
        if (result.Errors is not null) return this.ValidationErrors(result.Errors);
        if (result.FailureStatus is { } status) return Failure(status, result.FailureCode!, result.FailureMessage!);
        return Accepted(result.Value!);
    }

    // GET /api/ai/reports/2026/11/preview — AI에 보낼 입력 JSON 미리보기 (동의 전에도 볼 수 있다)
    // Content(문자열, "application/json"): 서비스가 만든 JSON 문자열을 그대로 보낸다 → 실제로 보내는 것과 글자 하나까지 같다
    [HttpGet("reports/{year:int}/{month:int}/preview")]
    public async Task<ActionResult> Preview(int year, int month, CancellationToken cancellationToken)
    {
        var result = await ai.PreviewAsync(year, month, cancellationToken);
        if (result.Errors is not null) return this.ValidationErrors(result.Errors);
        return Content(result.Value!, "application/json");
    }

    // ProblemDetails 오류 응답에 "code"(경우 구분용 짧은 값)를 더한다.
    // ProblemDetailsFactory: traceId 등 다른 오류 응답과 같은 기본 칸을 채워 준다. Extensions = 표준 칸 밖의 추가 값
    private ObjectResult Failure(int status, string code, string message)
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: status, detail: message);
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
