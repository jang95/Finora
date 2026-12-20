using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Finora.Api.Services.MarketData;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Finora.Api.Tests;

// 시세 갱신: 갱신할 때인지(시각), 공용 테이블 upsert, 키 없음 (결정 D37).
// 실제 PostgreSQL(Testcontainers)에 저장하고, 외부 API는 FakeHttpHandler가 흉내 낸다. 2026-12-14가 월요일이다
public class MarketDataRefresherTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    // 한국 시간 → UTC (한국 = UTC+9)
    private static DateTimeOffset Kst(int day, int hour) => new DateTimeOffset(2026, 12, day, hour, 0, 0, TimeSpan.FromHours(9));

    // 가짜 외부 API. stockDate: 주식·ETF 값이 있는 기준일, rateDate: 환율이 있는 날
    private static FakeHttpHandler FakeApis(DateOnly stockDate, DateOnly rateDate, params (string Code, string Price)[] stocks) => new(request =>
    {
        var url = request.RequestUri!.ToString();
        if (url.StartsWith(KoreaEximClient.Url))
        {
            return FakeHttpHandler.Json(FakeHttpHandler.Query(request, "searchdate") == rateDate.ToString("yyyyMMdd")
                ? """[{"result":1,"cur_unit":"USD","deal_bas_r":"1,410.2"},{"result":1,"cur_unit":"JPY(100)","deal_bas_r":"912.5"}]"""
                : "[]");
        }
        var basDt = FakeHttpHandler.Query(request, "basDt");
        if (basDt != stockDate.ToString("yyyyMMdd")) return FakeHttpHandler.Json(MarketDataClientTests.DataGoKrJson(0));
        if (url.StartsWith(DataGoKrClient.EtfUrl))
            return FakeHttpHandler.Json(MarketDataClientTests.DataGoKrJson(1, new { basDt, srtnCd = "900101", itmsNm = "가짜 ETF", clpr = 10050 }));
        var items = stocks.Select(s => MarketDataClientTests.StockItem(s.Code, $"가짜종목{s.Code}", s.Price, basDt: basDt)).ToArray();
        return FakeHttpHandler.Json(MarketDataClientTests.DataGoKrJson(items.Length, items));
    });

    private static MarketDataRefresher Refresher(FinoraDbContext db, FakeHttpHandler handler, DateTimeOffset now, bool keys = true)
    {
        var options = Options.Create(new MarketDataOptions
        {
            DataGoKrServiceKey = keys ? "test-only-key" : null,
            KoreaEximAuthKey = keys ? "test-only-key" : null,
        });
        return new MarketDataRefresher(
            db, new DataGoKrClient(new HttpClient(handler), options), new KoreaEximClient(new HttpClient(handler), options),
            options, new FixedClock(now), NullLogger<MarketDataRefresher>.Instance);
    }

    // 테스트마다 공용 테이블을 비우고 시작한다 (같은 클래스의 테스트는 같은 DB를 쓴다)
    private async Task<FinoraDbContext> CleanDbAsync()
    {
        var db = factory.CreateDb();
        await db.Securities.ExecuteDeleteAsync();
        await db.ExchangeRates.ExecuteDeleteAsync();
        return db;
    }

    private static Security FakeSecurity(string code, decimal price, DateOnly date) => new()
    {
        Code = code, Name = $"가짜종목{code}", Market = "KOSPI", ClosePrice = price, PriceDate = date, UpdatedAt = DateTime.UtcNow,
    };

    [Fact]
    public async Task NotDue_MakesNoCalls()
    {
        var db = await CleanDbAsync();
        db.Securities.Add(FakeSecurity("900001", 100m, new DateOnly(2026, 12, 14)));
        db.ExchangeRates.Add(new ExchangeRate { Currency = "USD", RateDate = new DateOnly(2026, 12, 15), Rate = 1400m, UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        var handler = FakeApis(new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 15));

        // 화요일 15시: 기대하는 최신 종가 = 월요일(있음), 환율 = 화요일(있음) → 부를 필요 없음
        var report = await Refresher(db, handler, Kst(15, 15)).RefreshAsync(force: false, CancellationToken.None);

        Assert.Equal(("Skipped", "Skipped"), (report.Stocks.Status, report.ExchangeRates.Status));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Due_UpsertsSecuritiesAndRates_KeepsMissingCodes()
    {
        var db = await CleanDbAsync();
        db.Securities.Add(FakeSecurity("900001", 100m, new DateOnly(2026, 12, 11)));
        // 새 목록에 없는 종목 (상장폐지 등) — 지우지 않고 둔다
        db.Securities.Add(FakeSecurity("900009", 777m, new DateOnly(2026, 12, 11)));
        await db.SaveChangesAsync();
        var monday = new DateOnly(2026, 12, 14);
        var tuesday = new DateOnly(2026, 12, 15);
        var handler = FakeApis(monday, tuesday, ("900001", "200"), ("900002", "3,000"));

        var report = await Refresher(db, handler, Kst(15, 15)).RefreshAsync(force: false, CancellationToken.None);

        Assert.Equal(("Updated", "Updated"), (report.Stocks.Status, report.ExchangeRates.Status));
        var saved = await factory.CreateDb().Securities.AsNoTracking().OrderBy(s => s.Code).ToListAsync();
        Assert.Equal(
            new[] { ("900001", 200m, monday, "KOSPI"), ("900002", 3000m, monday, "KOSPI"), ("900009", 777m, new DateOnly(2026, 12, 11), "KOSPI"), ("900101", 10050m, monday, "ETF") },
            saved.Select(s => (s.Code, s.ClosePrice, s.PriceDate, s.Market)));
        var rates = await factory.CreateDb().ExchangeRates.AsNoTracking().OrderBy(r => r.Currency).ToListAsync();
        Assert.Equal(new[] { ("JPY", 9.125m, tuesday), ("USD", 1410.2m, tuesday) }, rates.Select(r => (r.Currency, r.Rate, r.RateDate)));

        // 바로 다시 확인하면 이미 최신 → 외부 호출 없음
        var before = handler.Requests.Count;
        await Refresher(factory.CreateDb(), handler, Kst(15, 16)).RefreshAsync(force: false, CancellationToken.None);
        Assert.Equal(before, handler.Requests.Count);
    }

    [Fact]
    public async Task HolidayWithoutNewData_DoesNotDownloadAll()
    {
        var db = await CleanDbAsync();
        db.Securities.Add(FakeSecurity("900001", 100m, new DateOnly(2026, 12, 14)));
        await db.SaveChangesAsync();
        // 수요일 15시: 화요일 값을 기대하지만 화요일이 휴일이라 월요일 값이 최신
        var handler = FakeApis(new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 16), ("900001", "200"));

        var result = await Refresher(db, handler, Kst(16, 15)).RefreshStocksAsync(force: false, CancellationToken.None);

        Assert.Equal("UpToDate", result.Status);
        // 줄 1개짜리 확인 요청만 했다 (전체 1,000줄 요청 없음)
        Assert.All(handler.Requests, r => Assert.Contains("numOfRows=1&", r.Query));
        Assert.Equal(100m, (await factory.CreateDb().Securities.SingleAsync()).ClosePrice);
    }

    [Fact]
    public async Task NoKeys_NoCallsEvenWhenForced()
    {
        var db = await CleanDbAsync();
        var handler = FakeApis(new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 15), ("900001", "200"));

        var report = await Refresher(db, handler, Kst(15, 15), keys: false).RefreshAsync(force: true, CancellationToken.None);

        Assert.Equal(("Skipped", "Skipped"), (report.Stocks.Status, report.ExchangeRates.Status));
        Assert.Empty(handler.Requests);
        Assert.False(await db.Securities.AnyAsync());
    }

    [Fact]
    public async Task Upsert_DoesNotOverwriteNewerPrice()
    {
        var db = await CleanDbAsync();
        db.Securities.Add(FakeSecurity("900001", 100m, new DateOnly(2026, 12, 14)));
        await db.SaveChangesAsync();
        var refresher = Refresher(db, FakeApis(default, default), Kst(15, 15));

        await refresher.UpsertSecuritiesAsync([new SecurityQuote("900001", null, "가짜종목", "KOSPI", 50m, new DateOnly(2026, 12, 11))], CancellationToken.None);

        var saved = await factory.CreateDb().Securities.SingleAsync();
        Assert.Equal((100m, new DateOnly(2026, 12, 14)), (saved.ClosePrice, saved.PriceDate));
    }

    [Fact]
    public async Task RefreshService_SurvivesErrors_AndStopsWithoutKeys()
    {
        // MarketDataRefresher를 꺼낼 수 없는 서비스 목록 → 예외가 나도 RunOnceAsync 밖으로 나오지 않는다
        var emptyServices = new ServiceCollection().BuildServiceProvider();
        var noKeys = Options.Create(new MarketDataOptions());
        var service = new MarketDataRefreshService(
            emptyServices.GetRequiredService<IServiceScopeFactory>(), noKeys, new FixedClock(Kst(15, 15)), NullLogger<MarketDataRefreshService>.Instance);

        await service.RunOnceAsync(CancellationToken.None);

        // 키가 둘 다 없으면 1분을 기다리지도 않고 바로 끝난다
        // (.NET 10부터 ExecuteAsync는 다른 스레드에서 시작되므로 끝날 때까지 잠깐 기다린다. 1분 기다리기에 들어갔다면 시간 초과로 실패)
        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
