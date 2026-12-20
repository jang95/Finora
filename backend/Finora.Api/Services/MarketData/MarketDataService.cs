using Finora.Api.Data;
using Finora.Api.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Finora.Api.Services.MarketData;

// 저장된 공용 시세 읽기 (결정 D37): 종목 검색, 환율, 갱신 상태, 사용자 종목에 쓸 시세 찾기.
// 공용 테이블이라 Global Query Filter가 없고, 여기서는 읽기만 한다 (쓰기는 MarketDataRefresher)
public class MarketDataService(FinoraDbContext db, IOptions<MarketDataOptions> options)
{
    public const int MinQueryLength = 2;
    public const int MaxResults = 20;

    // 이름 일부 또는 종목코드 앞자리로 찾는다. 2글자 미만이면 빈 목록 (한 글자로는 결과가 너무 많다)
    // 순서: 코드가 정확히 같음 → 이름이 검색어로 시작 → 이름이 짧은 것 → 이름 가나다순
    public async Task<List<SecurityResponse>> SearchAsync(string? query, CancellationToken cancellationToken)
    {
        var q = query?.Trim() ?? "";
        if (q.Length < MinQueryLength) return [];
        if (q.Length > 50) q = q[..50];
        var upper = q.ToUpperInvariant();

        // ToUpper().Contains(...): 대소문자 구분 없이 찾는다 (KODEX = kodex). PostgreSQL에서는 upper(...)와 strpos로 바뀐다.
        // Contains는 LIKE가 아니라서 검색어의 %·_가 특수 문자로 해석되지 않는다
        return await db.Securities.AsNoTracking()
            .Where(s => s.Code.StartsWith(upper) || s.Name.ToUpper().Contains(upper))
            .OrderByDescending(s => s.Code == upper)
            .ThenByDescending(s => s.Name.ToUpper().StartsWith(upper))
            .ThenBy(s => s.Name.Length)
            .ThenBy(s => s.Name)
            .Take(MaxResults)
            .Select(s => new SecurityResponse(s.Code, s.Name, s.Market, s.ClosePrice, s.PriceDate))
            .ToListAsync(cancellationToken);
    }

    // 통화마다 date(없으면 오늘까지 전체) 이전의 가장 최근 환율. 거래 입력 창의 "그날 환율" 기본값에도 쓴다
    public async Task<List<ExchangeRateResponse>> GetLatestRatesAsync(DateOnly? date, CancellationToken cancellationToken)
    {
        var rates = await LatestRatesAsync(date, cancellationToken);
        return rates.Values
            .OrderBy(r => r.Currency)
            .Select(r => new ExchangeRateResponse(r.Currency, r.RateDate, r.Rate))
            .ToList();
    }

    public async Task<MarketDataStatusResponse> GetStatusAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        return new MarketDataStatusResponse(
            settings.HasDataGoKrKey,
            settings.HasKoreaEximKey,
            await db.Securities.MaxAsync(s => (DateOnly?)s.PriceDate, cancellationToken),
            await db.ExchangeRates.MaxAsync(r => (DateOnly?)r.RateDate, cancellationToken),
            await db.Securities.CountAsync(cancellationToken));
    }

    // 사용자 종목 계산(StockService)에 쓸 시세 묶음. codes: 원화 자동 종목의 종목코드(대문자)
    public async Task<MarketQuotes> GetQuotesAsync(IReadOnlyCollection<string> codes, bool needRates, CancellationToken cancellationToken)
    {
        Dictionary<string, SecurityPrice> securities = codes.Count == 0
            ? []
            : await db.Securities.AsNoTracking()
                .Where(s => codes.Contains(s.Code))
                .ToDictionaryAsync(s => s.Code, s => new SecurityPrice(s.ClosePrice, s.PriceDate, s.UpdatedAt), cancellationToken);
        Dictionary<string, MarketRate> rates = needRates ? await LatestRatesAsync(null, cancellationToken) : [];
        return new MarketQuotes(securities, rates);
    }

    // 이 코드가 공용 종목 목록에 있는지 (종목 자동 시세를 켤 수 있는지)
    public Task<bool> SecurityExistsAsync(string code, CancellationToken cancellationToken) =>
        db.Securities.AnyAsync(s => s.Code == code, cancellationToken);

    // 통화별 가장 최근 환율 (date가 있으면 그날 이전에서). 환율 표는 하루 5줄이라 날짜로 거른 뒤 C#에서 통화마다 최신을 고른다
    // 엔화처럼 소수가 길어도 거래 환율 칸(소수 넷째 자리)에 그대로 넣을 수 있게 반올림한다
    private async Task<Dictionary<string, MarketRate>> LatestRatesAsync(DateOnly? date, CancellationToken cancellationToken)
    {
        var query = db.ExchangeRates.AsNoTracking();
        if (date is { } until) query = query.Where(r => r.RateDate <= until);
        // 최근 30일만 읽는다 (통화마다 최신 하나만 필요하므로 오래된 줄을 모두 읽지 않는다)
        var latestDate = await query.MaxAsync(r => (DateOnly?)r.RateDate, cancellationToken);
        if (latestDate is null) return [];
        var from = latestDate.Value.AddDays(-30);
        var rows = await query.Where(r => r.RateDate >= from).ToListAsync(cancellationToken);
        return rows
            .GroupBy(r => r.Currency)
            .Select(g => g.MaxBy(r => r.RateDate)!)
            .ToDictionary(r => r.Currency, r => new MarketRate(r.Currency, r.RateDate, Math.Round(r.Rate, 4, MidpointRounding.AwayFromZero)));
    }
}

public record SecurityPrice(decimal ClosePrice, DateOnly PriceDate, DateTime UpdatedAt);

public record MarketRate(string Currency, DateOnly RateDate, decimal Rate);

// 사용자 종목 응답을 만들 때 쓰는 시세 (종목코드 → 종가, 통화 → 최근 환율)
public record MarketQuotes(IReadOnlyDictionary<string, SecurityPrice> Securities, IReadOnlyDictionary<string, MarketRate> Rates)
{
    public static readonly MarketQuotes Empty = new(new Dictionary<string, SecurityPrice>(), new Dictionary<string, MarketRate>());
}
