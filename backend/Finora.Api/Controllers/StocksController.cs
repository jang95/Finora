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

    // GET /api/stocks/summary — 투자 화면 합계 (평가금액·평가손익·수익률·실현손익·배당)
    // "summary"는 {id:int}와 겹치지 않는다 (SavingsController 설명 참고)
    [HttpGet("summary")]
    public Task<StockSummaryResponse> GetSummary(CancellationToken cancellationToken) => stocks.GetSummaryAsync(cancellationToken);

    // GET /api/stocks/{id} — 종목 + 계산 결과 + 거래내역. 내 종목이 아니면 404
    [HttpGet("{id:int}")]
    public async Task<ActionResult<StockDetailResponse>> Get(int id, CancellationToken cancellationToken) =>
        ToResponse(await stocks.GetAsync(id, cancellationToken));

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

    // POST /api/stocks/{id}/trades — 매수 / 매도 / 배당 기록. 201 + 저장된 거래. 보유수량보다 많이 팔면 400
    [HttpPost("{id:int}/trades")]
    public async Task<ActionResult<StockTradeResponse>> CreateTrade(int id, [FromBody] SaveStockTradeRequest request, CancellationToken cancellationToken)
    {
        var result = await stocks.CreateTradeAsync(id, request, cancellationToken);
        if (result.Value is not null) return StatusCode(StatusCodes.Status201Created, result.Value);
        return ToResponse(result);
    }

    // PUT /api/stocks/{id}/trades/{tradeId} — 거래 수정
    [HttpPut("{id:int}/trades/{tradeId:int}")]
    public async Task<ActionResult<StockTradeResponse>> UpdateTrade(
        int id, int tradeId, [FromBody] SaveStockTradeRequest request, CancellationToken cancellationToken) =>
        ToResponse(await stocks.UpdateTradeAsync(id, tradeId, request, cancellationToken));

    // DELETE /api/stocks/{id}/trades/{tradeId} — 거래 삭제. 204. 지우면 뒤의 매도가 보유수량을 넘으면 409
    [HttpDelete("{id:int}/trades/{tradeId:int}")]
    public async Task<IActionResult> DeleteTrade(int id, int tradeId, CancellationToken cancellationToken)
    {
        var result = await stocks.DeleteTradeAsync(id, tradeId, cancellationToken);
        if (result.IsNotFound) return NotFound();
        if (result.ConflictMessage is not null) return Problem(detail: result.ConflictMessage, statusCode: StatusCodes.Status409Conflict);
        return NoContent();
    }

    // ServiceResult → HTTP 응답 (SavingsController.ToResponse와 같다)
    private ActionResult<T> ToResponse<T>(ServiceResult<T> result)
    {
        if (result.IsNotFound) return NotFound();
        if (result.Errors is not null) return this.ValidationErrors(result.Errors);
        if (result.ConflictMessage is not null) return Problem(detail: result.ConflictMessage, statusCode: StatusCodes.Status409Conflict);
        return result.Value!;
    }
}
