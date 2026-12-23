using Finora.Api.DTOs;
using Finora.Api.Services.MarketData;
using Microsoft.AspNetCore.Mvc;

namespace Finora.Api.Controllers;

// 공용 시세 API (결정 D37). 로그인해야 호출할 수 있고(기본 정책), 읽기만 한다.
// 주소가 세 갈래라 클래스에 [Route]를 두지 않고 메서드마다 전체 주소를 적는다
[ApiController]
public class MarketDataController(MarketDataService marketData) : ControllerBase
{
    // GET /api/securities?q=삼성 — 이름 일부나 종목코드 앞자리로 국내 종목 검색 (최대 20개, 2글자 미만이면 빈 목록)
    [HttpGet("api/securities")]
    public Task<List<SecurityResponse>> Search([FromQuery] string? q, CancellationToken cancellationToken) =>
        marketData.SearchAsync(q, cancellationToken);

    // GET /api/exchange-rates/latest — 통화마다 가장 최근 환율
    // GET /api/exchange-rates/latest?date=2026-12-18 — 그날(없으면 그 전 가장 최근) 환율. 거래 입력 창의 기본 환율
    [HttpGet("api/exchange-rates/latest")]
    public Task<List<ExchangeRateResponse>> GetLatestRates([FromQuery] DateOnly? date, CancellationToken cancellationToken) =>
        marketData.GetLatestRatesAsync(date, cancellationToken);

    // GET /api/market-data/status — 자동 갱신 상태 (키 설정 여부는 true/false만, 마지막 기준일)
    [HttpGet("api/market-data/status")]
    public Task<MarketDataStatusResponse> GetStatus(CancellationToken cancellationToken) =>
        marketData.GetStatusAsync(cancellationToken);
}
