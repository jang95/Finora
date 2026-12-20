using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Finora.Api.Services.MarketData;

// 시세를 외부 API에서 받아 공용 테이블(Securities, ExchangeRates)에 저장한다 (결정 D37).
// 자동 갱신(MarketDataRefreshService, 1시간마다)과 수동 명령어(market refresh)가 같이 쓴다.
// force = false: 갱신할 때가 아니면(MarketDataSchedule) 외부 호출 없이 끝낸다. true: 시간과 상관없이 받는다 (명령어)
public class MarketDataRefresher(
    FinoraDbContext db,
    DataGoKrClient dataGoKr,
    KoreaEximClient koreaExim,
    IOptions<MarketDataOptions> options,
    TimeProvider time,
    ILogger<MarketDataRefresher> logger)
{
    private readonly MarketDataOptions _options = options.Value;

    // 한 부분(주식/환율)의 결과. Status: Skipped(키 없음·아직 때가 아님), UpToDate(받아 봤지만 새 값 없음), Updated, Failed
    public record PartResult(string Status, string Message);

    public record Report(PartResult Stocks, PartResult ExchangeRates);

    public async Task<Report> RefreshAsync(bool force, CancellationToken cancellationToken)
    {
        // 한쪽이 실패해도 다른 쪽은 진행한다
        var stocks = await RefreshStocksAsync(force, cancellationToken);
        var rates = await RefreshExchangeRatesAsync(force, cancellationToken);
        return new Report(stocks, rates);
    }

    public async Task<PartResult> RefreshStocksAsync(bool force, CancellationToken cancellationToken)
    {
        if (!_options.HasDataGoKrKey) return new("Skipped", "공공데이터포털 인증키가 없어 주식 시세 갱신을 건너뜁니다.");

        var now = KoreaTime.Now(time);
        // (DateOnly?): 행이 없으면 null이 되게 nullable로 바꿔서 Max를 구한다 (그냥 Max는 빈 테이블에서 예외)
        var latestStored = await db.Securities.MaxAsync(s => (DateOnly?)s.PriceDate, cancellationToken);
        if (!force && !MarketDataSchedule.StocksDue(now, latestStored))
            return new("Skipped", $"주식 시세가 최신입니다 ({latestStored}).");

        var baseDate = await dataGoKr.FindLatestBaseDateAsync(DateOnly.FromDateTime(now), cancellationToken);
        if (!baseDate.Success) return Failed("주식", baseDate.Error!);
        // 공휴일 등으로 새 값이 아직 없다 → 전체를 다시 받지 않는다
        if (!force && latestStored >= baseDate.Value)
            return new("UpToDate", $"새 주식 시세가 아직 없습니다 (최근 {baseDate.Value}).");

        var stockQuotes = await dataGoKr.GetStockPricesAsync(baseDate.Value, cancellationToken);
        var etfQuotes = await dataGoKr.GetEtfPricesAsync(baseDate.Value, cancellationToken);
        // 받은 쪽만 저장한다. 둘 다 실패하면 실패
        var quotes = new List<SecurityQuote>();
        if (stockQuotes.Success) quotes.AddRange(stockQuotes.Value!);
        if (etfQuotes.Success) quotes.AddRange(etfQuotes.Value!);
        if (!stockQuotes.Success && !etfQuotes.Success) return Failed("주식", stockQuotes.Error!);

        var (added, updated) = await UpsertSecuritiesAsync(quotes, cancellationToken);
        var warning = !stockQuotes.Success ? $" (주식 실패: {stockQuotes.Error})" : !etfQuotes.Success ? $" (ETF 실패: {etfQuotes.Error})" : "";
        var message = $"{baseDate.Value} 종가 저장: 새 종목 {added}개, 갱신 {updated}개{warning}";
        logger.LogInformation("시세 갱신 — {Message}", message);
        return new("Updated", message);
    }

    public async Task<PartResult> RefreshExchangeRatesAsync(bool force, CancellationToken cancellationToken)
    {
        if (!_options.HasKoreaEximKey) return new("Skipped", "수출입은행 인증키가 없어 환율 갱신을 건너뜁니다.");

        var now = KoreaTime.Now(time);
        var latestStored = await db.ExchangeRates.MaxAsync(r => (DateOnly?)r.RateDate, cancellationToken);
        if (!force && !MarketDataSchedule.RatesDue(now, latestStored))
            return new("Skipped", $"환율이 최신입니다 ({latestStored}).");

        var rates = await koreaExim.GetLatestAsync(DateOnly.FromDateTime(now), cancellationToken);
        if (!rates.Success) return Failed("환율", rates.Error!);
        if (rates.Value!.Count == 0) return new("UpToDate", "받을 수 있는 환율이 없습니다.");

        var saved = await UpsertRatesAsync(rates.Value, cancellationToken);
        var message = $"{rates.Value[0].RateDate} 환율 저장: {saved}개 통화";
        logger.LogInformation("시세 갱신 — {Message}", message);
        return new("Updated", message);
    }

    // 종목코드로 찾아 있으면 고치고 없으면 추가한다(upsert). 목록에서 사라진 종목(상장폐지 등)은 지우지 않는다:
    // 사용자 종목이 그 코드를 가리키고 있을 수 있고, 마지막 종가라도 보여주는 편이 낫다
    public async Task<(int Added, int Updated)> UpsertSecuritiesAsync(IReadOnlyCollection<SecurityQuote> quotes, CancellationToken cancellationToken)
    {
        var existing = await db.Securities.ToDictionaryAsync(s => s.Code, cancellationToken);
        var nowUtc = time.GetUtcNow().UtcDateTime;
        int added = 0, updated = 0;
        foreach (var quote in quotes)
        {
            if (existing.TryGetValue(quote.Code, out var security))
            {
                // 이미 더 최근 값이 있으면 예전 값으로 덮지 않는다
                if (security.PriceDate > quote.PriceDate) continue;
                if (security.PriceDate != quote.PriceDate || security.ClosePrice != quote.ClosePrice || security.Name != quote.Name) updated++;
            }
            else
            {
                security = new Security { Code = quote.Code };
                db.Securities.Add(security);
                // 같은 응답 안에 같은 코드가 또 나오면 새로 추가하지 않고 이 줄을 고친다
                existing[quote.Code] = security;
                added++;
            }
            security.Isin = quote.Isin ?? security.Isin;
            security.Name = quote.Name;
            security.Market = quote.Market;
            security.ClosePrice = quote.ClosePrice;
            security.PriceDate = quote.PriceDate;
            security.UpdatedAt = nowUtc;
        }
        await db.SaveChangesAsync(cancellationToken);
        return (added, updated);
    }

    // (통화, 날짜)로 찾아 있으면 고치고 없으면 추가한다
    public async Task<int> UpsertRatesAsync(IReadOnlyCollection<ExchangeRateQuote> quotes, CancellationToken cancellationToken)
    {
        var dates = quotes.Select(q => q.RateDate).Distinct().ToList();
        var existing = await db.ExchangeRates.Where(r => dates.Contains(r.RateDate)).ToListAsync(cancellationToken);
        var nowUtc = time.GetUtcNow().UtcDateTime;
        foreach (var quote in quotes)
        {
            var rate = existing.FirstOrDefault(r => r.Currency == quote.Currency && r.RateDate == quote.RateDate);
            if (rate is null)
            {
                rate = new ExchangeRate { Currency = quote.Currency, RateDate = quote.RateDate };
                db.ExchangeRates.Add(rate);
                existing.Add(rate);
            }
            rate.Rate = quote.Rate;
            rate.UpdatedAt = nowUtc;
        }
        await db.SaveChangesAsync(cancellationToken);
        return quotes.Count;
    }

    private PartResult Failed(string part, string error)
    {
        // 경고 로그. 오류 문구에는 인증키·주소가 없다 (클라이언트가 만들 때 넣지 않는다)
        logger.LogWarning("{Part} 시세 갱신 실패: {Error}", part, error);
        return new("Failed", error);
    }
}
