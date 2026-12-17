using Finora.Api.DTOs;
using Finora.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Finora.Api.Controllers;

// 주식 종목 API (결정 D31). 로그인해야 호출할 수 있다. 규칙은 StockService가 처리한다 (AccountsController와 같은 구조)
[ApiController]
[Route("api/stocks")]
public class StocksController(StockService stocks) : ControllerBase
{
    // GET /api/stocks — 내 종목 목록 + 보유수량·평균매수가·손익 (Backend 계산)
    [HttpGet]
    public Task<List<StockResponse>> GetAll(CancellationToken cancellationToken) => stocks.GetAllAsync(cancellationToken);

    // POST /api/stocks — 등록. 201 + 만든 종목
    [HttpPost]
    public async Task<ActionResult<StockResponse>> Create([FromBody] SaveStockRequest request, CancellationToken cancellationToken)
    {
        var result = await stocks.CreateAsync(request, cancellationToken);
        if (result.Errors is not null) return this.ValidationErrors(result.Errors);
        return StatusCode(StatusCodes.Status201Created, result.Value);
    }

    // PUT /api/stocks/{id} — 수정 (현재가 입력 포함)
    [HttpPut("{id:int}")]
    public async Task<ActionResult<StockResponse>> Update(int id, [FromBody] SaveStockRequest request, CancellationToken cancellationToken)
    {
        var result = await stocks.UpdateAsync(id, request, cancellationToken);
        if (result.IsNotFound) return NotFound();
        if (result.Errors is not null) return this.ValidationErrors(result.Errors);
        return result.Value!;
    }

    // DELETE /api/stocks/{id} — 삭제 (거래내역도 함께). 204
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        var result = await stocks.DeleteAsync(id, cancellationToken);
        if (result.IsNotFound) return NotFound();
        return NoContent();
    }
}
