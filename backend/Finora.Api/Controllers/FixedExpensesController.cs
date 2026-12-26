using Finora.Api.DTOs;
using Finora.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Finora.Api.Controllers;

// 고정 지출 API (결정 D40). 로그인해야 호출할 수 있다. 규칙은 FixedExpenseService가 처리한다 (AccountsController와 같은 구조)
[ApiController]
[Route("api/fixed-expenses")]
public class FixedExpensesController(FixedExpenseService fixedExpenses) : ControllerBase
{
    // GET /api/fixed-expenses — 내 고정 지출 목록 + 한 달 합계 (일시정지 항목도 목록에는 포함)
    [HttpGet]
    public Task<FixedExpenseListResponse> GetAll(CancellationToken cancellationToken) => fixedExpenses.GetAllAsync(cancellationToken);

    // GET /api/fixed-expenses/upcoming — 이번 달 남은 고정 지출 합계 + 다가오는 결제 (대시보드 카드)
    [HttpGet("upcoming")]
    public Task<FixedExpenseUpcomingResponse> GetUpcoming(CancellationToken cancellationToken) => fixedExpenses.GetUpcomingAsync(cancellationToken);

    // POST /api/fixed-expenses — 등록. 201 + 만든 항목
    [HttpPost]
    public async Task<ActionResult<FixedExpenseResponse>> Create([FromBody] SaveFixedExpenseRequest request, CancellationToken cancellationToken)
    {
        var result = await fixedExpenses.CreateAsync(request, cancellationToken);
        if (result.Errors is not null) return this.ValidationErrors(result.Errors);
        return StatusCode(StatusCodes.Status201Created, result.Value);
    }

    // PUT /api/fixed-expenses/{id} — 수정 (일시정지·재개 포함)
    [HttpPut("{id:int}")]
    public async Task<ActionResult<FixedExpenseResponse>> Update(int id, [FromBody] SaveFixedExpenseRequest request, CancellationToken cancellationToken)
    {
        var result = await fixedExpenses.UpdateAsync(id, request, cancellationToken);
        if (result.IsNotFound) return NotFound();
        if (result.Errors is not null) return this.ValidationErrors(result.Errors);
        if (result.ConflictMessage is not null) return Problem(detail: result.ConflictMessage, statusCode: StatusCodes.Status409Conflict);
        return result.Value!;
    }

    // DELETE /api/fixed-expenses/{id} — 삭제. 204
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        var result = await fixedExpenses.DeleteAsync(id, cancellationToken);
        if (result.IsNotFound) return NotFound();
        if (result.ConflictMessage is not null) return Problem(detail: result.ConflictMessage, statusCode: StatusCodes.Status409Conflict);
        return NoContent();
    }
}
