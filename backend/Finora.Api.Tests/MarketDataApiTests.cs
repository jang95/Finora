using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Finora.Api.Data.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Finora.Api.Tests;

// 공용 시세 API(종목 검색·환율·상태)와 종목의 자동 시세 (결정 D37). 종목·가격·환율은 모두 가짜 예시다.
// 같은 클래스의 테스트가 같은 DB를 쓰므로 테스트마다 다른 종목코드(91xxxx, 92xxxx ...)를 쓴다
public class MarketDataApiTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private readonly WebApplicationFactory<Program> _server =
        factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000"));

    private async Task SeedSecuritiesAsync(params (string Code, string Name, decimal Price)[] items)
    {
        await using var db = _server.CreateDb();
        foreach (var (code, name, price) in items)
            db.Securities.Add(new Security { Code = code, Name = name, Market = "KOSPI", ClosePrice = price, PriceDate = new DateOnly(2026, 12, 18), UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    private static async Task<List<JsonElement>> SearchAsync(HttpClient client, string q) =>
        (await client.GetFromJsonAsync<List<JsonElement>>($"/api/securities?q={Uri.EscapeDataString(q)}"))!;

    [Fact]
    public async Task Search_ByNameOrCodePrefix()
    {
        await SeedSecuritiesAsync(("910001", "가짜검색전자우", 50_000m), ("910002", "가짜검색전자", 60_000m), ("910003", "우리가짜검색", 1_000m), ("910004", "가짜KODEX 200", 30_000m));
        var client = await _server.RegisterAndLoginAsync();

        // 1글자는 빈 목록
        Assert.Empty(await SearchAsync(client, "가"));
        // 이름 일부: 검색어로 시작하는 이름 → 짧은 이름 먼저
        var byName = await SearchAsync(client, "가짜검색");
        Assert.Equal(new[] { "910002", "910001", "910003" }, byName.Select(s => s.GetProperty("code").GetString()));
        var first = byName[0];
        Assert.Equal(("가짜검색전자", "KOSPI", 60_000m, "2026-12-18"),
            (first.GetProperty("name").GetString(), first.GetProperty("market").GetString(), first.GetProperty("closePrice").GetDecimal(), first.GetProperty("priceDate").GetString()));
        // 코드 앞자리, 대소문자 구분 없음
        Assert.Equal(4, (await SearchAsync(client, "9100")).Count);
        Assert.Equal("910004", Assert.Single(await SearchAsync(client, "kodex")).GetProperty("code").GetString());
        // %·_는 특수 문자가 아니다
        Assert.Empty(await SearchAsync(client, "%%"));

        // 로그인하지 않으면 401
        var anonymous = _server.CreateHttpsClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/securities?q=가짜")).StatusCode);
    }

    [Fact]
    public async Task Search_ReturnsAtMost20()
    {
        await SeedSecuritiesAsync(Enumerable.Range(0, 25).Select(i => ($"9110{i:D2}", $"가짜다수종목{i:D2}", 1m)).ToArray());
        var client = await _server.RegisterAndLoginAsync();

        Assert.Equal(20, (await SearchAsync(client, "가짜다수")).Count);
    }

    [Fact]
    public async Task ExchangeRates_LatestAndByDate_AndForeignAutoStock()
    {
        await using (var db = _server.CreateDb())
        {
            db.ExchangeRates.AddRange(
                new ExchangeRate { Currency = "USD", RateDate = new DateOnly(2026, 12, 14), Rate = 1400m, UpdatedAt = DateTime.UtcNow },
                new ExchangeRate { Currency = "USD", RateDate = new DateOnly(2026, 12, 15), Rate = 1410.5m, UpdatedAt = DateTime.UtcNow },
                new ExchangeRate { Currency = "JPY", RateDate = new DateOnly(2026, 12, 14), Rate = 9.125m, UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var client = await _server.RegisterAndLoginAsync();

        var latest = (await client.GetFromJsonAsync<List<JsonElement>>("/api/exchange-rates/latest"))!;
        Assert.Equal(new[] { ("JPY", "2026-12-14", 9.125m), ("USD", "2026-12-15", 1410.5m) },
            latest.Select(r => (r.GetProperty("currency").GetString()!, r.GetProperty("rateDate").GetString()!, r.GetProperty("rate").GetDecimal())));
        // 그날(없으면 그 전 최신) 환율 — 거래 입력 창 기본값
        var onMonday = (await client.GetFromJsonAsync<List<JsonElement>>("/api/exchange-rates/latest?date=2026-12-14"))!;
        Assert.Equal(1400m, onMonday.Single(r => r.GetProperty("currency").GetString() == "USD").GetProperty("rate").GetDecimal());
        Assert.Empty((await client.GetFromJsonAsync<List<JsonElement>>("/api/exchange-rates/latest?date=2026-12-13"))!);

        // 외화 종목 Auto: 지금 환율 = 최근 환율, 현재가는 직접 입력값
        var account = await CreateAccountAsync(client);
        var stock = await CreateStockAsync(client, new { accountId = account, name = "가짜 해외주식", currency = "USD", currentPrice = 100m, currentExchangeRate = 1300m, priceSource = "Auto" });
        Assert.Equal(1410.5m, stock.GetProperty("currentExchangeRate").GetDecimal());
        Assert.Equal("2026-12-15", stock.GetProperty("exchangeRateDate").GetString());
        Assert.Equal(100m, stock.GetProperty("currentPrice").GetDecimal());
        Assert.Equal("Auto", stock.GetProperty("priceSource").GetString());

        // 환율을 직접 고치면(Manual) 그 값
        var manual = await UpdateStockAsync(client, stock.GetProperty("id").GetInt32(),
            new { accountId = account, name = "가짜 해외주식", currency = "USD", currentPrice = 100m, currentExchangeRate = 1350m, priceSource = "Manual" });
        Assert.Equal(1350m, manual.GetProperty("currentExchangeRate").GetDecimal());
        Assert.False(manual.TryGetProperty("exchangeRateDate", out _));
    }

    [Fact]
    public async Task KrwAutoStock_UsesClosePrice_ManualSwitch_AndBack()
    {
        await SeedSecuritiesAsync(("920001", "가짜자동전자", 50_000m));
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client);

        // Auto면 요청의 현재가(1원)는 무시하고 공용 종가를 쓴다
        var created = await CreateStockAsync(client, new { accountId = account, name = "가짜자동전자", symbol = "920001", currentPrice = 1m, priceSource = "Auto" });
        var id = created.GetProperty("id").GetInt32();
        Assert.Equal(50_000m, created.GetProperty("currentPrice").GetDecimal());
        Assert.Equal("2026-12-18", created.GetProperty("priceDate").GetString());
        var buy = await client.PostAsJsonAsync($"/api/stocks/{id}/trades", new { type = "Buy", date = "2026-03-02", quantity = 10, price = 40_000 });
        Assert.Equal(HttpStatusCode.Created, buy.StatusCode);

        // 공용 종가가 바뀌면 조회할 때 바로 반영된다 (저장하지 않고 JOIN으로 계산)
        await using (var db = _server.CreateDb())
        {
            await db.Securities.Where(s => s.Code == "920001").ExecuteUpdateAsync(u => u.SetProperty(s => s.ClosePrice, 55_000m));
        }
        var listed = Assert.Single((await client.GetFromJsonAsync<List<JsonElement>>("/api/stocks"))!);
        Assert.Equal(55_000m, listed.GetProperty("currentPrice").GetDecimal());
        Assert.Equal(550_000m, listed.GetProperty("marketValue").GetDecimal());
        Assert.Equal(550_000m, (await client.GetFromJsonAsync<JsonElement>("/api/stocks/summary")).GetProperty("marketValue").GetDecimal());

        // 직접 고치면 Manual — 입력한 값, 기준일 없음
        var manual = await UpdateStockAsync(client, id, new { accountId = account, name = "가짜자동전자", symbol = "920001", currentPrice = 45_000m, priceSource = "Manual" });
        Assert.Equal(("Manual", 45_000m), (manual.GetProperty("priceSource").GetString(), manual.GetProperty("currentPrice").GetDecimal()));
        Assert.False(manual.TryGetProperty("priceDate", out _));

        // "자동 시세로 되돌리기": 다시 공용 종가. 직접 입력값(45,000)은 지우지 않고 남겨 둔다
        var back = await UpdateStockAsync(client, id, new { accountId = account, name = "가짜자동전자", symbol = "920001", currentPrice = 45_000m, priceSource = "Auto" });
        Assert.Equal(55_000m, back.GetProperty("currentPrice").GetDecimal());
        await using (var db = _server.CreateDb())
            Assert.Equal(45_000m, (await db.Stocks.IgnoreQueryFilters().SingleAsync(s => s.Id == id)).CurrentPrice);

        // priceSource를 보내지 않으면 지금 설정(Auto) 유지
        var renamed = await UpdateStockAsync(client, id, new { accountId = account, name = "가짜자동전자2", symbol = "920001", currentPrice = 1m });
        Assert.Equal(("Auto", 55_000m), (renamed.GetProperty("priceSource").GetString(), renamed.GetProperty("currentPrice").GetDecimal()));
    }

    [Fact]
    public async Task KrwAuto_RequiresKnownSymbol()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await CreateAccountAsync(client);

        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", new { accountId = account, name = "가짜", symbol = "999999", priceSource = "Auto" }), "priceSource");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/stocks", new { accountId = account, name = "가짜", priceSource = "Auto" }), "priceSource");
        // 기존 종목은 Manual 기본값
        var plain = await CreateStockAsync(client, new { accountId = account, name = "가짜", currentPrice = 1000m });
        Assert.Equal("Manual", plain.GetProperty("priceSource").GetString());
    }

    [Fact]
    public async Task Status_ShowsOnlyWhetherKeysAreSet()
    {
        await SeedSecuritiesAsync(("930001", "가짜상태", 1m));
        // 키가 설정된 서버 (자동 갱신은 PostgresApiFactory가 꺼 둔 그대로 → 실제 호출 없음)
        var withKey = _server.WithWebHostBuilder(b => b.UseSetting("MarketData:DataGoKrServiceKey", "fake-secret-value"));
        var client = await withKey.RegisterAndLoginAsync();

        var response = await client.GetAsync("/api/market-data/status");
        var text = await response.Content.ReadAsStringAsync();
        var status = JsonSerializer.Deserialize<JsonElement>(text);

        Assert.True(status.GetProperty("stockPricesEnabled").GetBoolean());
        Assert.False(status.GetProperty("exchangeRatesEnabled").GetBoolean());
        Assert.Equal("2026-12-18", status.GetProperty("latestPriceDate").GetString());
        Assert.True(status.GetProperty("securityCount").GetInt32() >= 1);
        // 키 값은 응답 어디에도 없다
        Assert.DoesNotContain("fake-secret-value", text);
    }

    private static async Task<int> CreateAccountAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/accounts", new { name = "증권 계좌", type = "Brokerage", openingBalance = 0, openingDate = "2026-01-01" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static async Task<JsonElement> CreateStockAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/stocks", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> UpdateStockAsync(HttpClient client, int id, object body)
    {
        var response = await client.PutAsJsonAsync($"/api/stocks/{id}", body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(body.GetProperty("errors").EnumerateObject(), e => e.Name.Equals(field, StringComparison.OrdinalIgnoreCase));
    }
}
