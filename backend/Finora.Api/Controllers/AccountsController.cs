using Finora.Api.DTOs;
using Finora.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Finora.Api.Controllers;

// 계좌 API (결정 D30). 로그인해야 호출할 수 있다. 규칙은 AccountService가 처리한다 (CategoriesController와 같은 구조)
[ApiController]
[Route("api/accounts")]
public class AccountsController(AccountService accounts) : ControllerBase
{
    // GET /api/accounts — 내 계좌 목록 (쓰지 않는 계좌도 포함, 화면이 나눠서 보여준다)
    [HttpGet]
    public Task<List<AccountResponse>> GetAll(CancellationToken cancellationToken) => accounts.GetAllAsync(cancellationToken);

    // GET /api/accounts/summary — 총자산 (계좌 합계 + 저금 합계)
    [HttpGet("summary")]
    public Task<AssetSummaryResponse> GetSummary(CancellationToken cancellationToken) => accounts.GetSummaryAsync(cancellationToken);

    // POST /api/accounts — 등록. 201 + 만든 계좌
    [HttpPost]
    public async Task<ActionResult<AccountResponse>> Create([FromBody] SaveAccountRequest request, CancellationToken cancellationToken)
    {
        var result = await accounts.CreateAsync(request, cancellationToken);
        if (result.Errors is not null) return this.ValidationErrors(result.Errors);
        return StatusCode(StatusCodes.Status201Created, result.Value);
    }

    // PUT /api/accounts/{id} — 수정 (사용 안 함으로 바꾸기 포함)
    [HttpPut("{id:int}")]
    public async Task<ActionResult<AccountResponse>> Update(int id, [FromBody] SaveAccountRequest request, CancellationToken cancellationToken)
    {
        var result = await accounts.UpdateAsync(id, request, cancellationToken);
        if (result.IsNotFound) return NotFound();
        if (result.Errors is not null) return this.ValidationErrors(result.Errors);
        return result.Value!;
    }

    // DELETE /api/accounts/{id} — 삭제. 204. 거래가 있으면 409
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        var result = await accounts.DeleteAsync(id, cancellationToken);
        if (result.IsNotFound) return NotFound();
        if (result.ConflictMessage is not null) return Problem(detail: result.ConflictMessage, statusCode: StatusCodes.Status409Conflict);
        return NoContent();
    }
}
