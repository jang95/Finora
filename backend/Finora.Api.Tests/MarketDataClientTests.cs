using System.Net;
using System.Text.Json;
using Finora.Api.Services.MarketData;
using Microsoft.Extensions.Options;

namespace Finora.Api.Tests;

// 시세 API 응답 읽기 (결정 D37). 실제 인터넷 대신 FakeHttpHandler가 응답한다. 종목·가격은 모두 가짜 예시다
public class MarketDataClientTests
{
    private static readonly DateOnly Day = new(2026, 12, 18);

    // 공공데이터포털 응답 모양 (response.header / body.items.item[])
    public static string DataGoKrJson(int totalCount, params object[] items) => JsonSerializer.Serialize(new
    {
        response = new
        {
            header = new { resultCode = "00", resultMsg = "NORMAL SERVICE." },
            body = new { numOfRows = items.Length, pageNo = 1, totalCount, items = new { item = items } },
        },
    });

    public static object StockItem(string code, string name, string clpr, string market = "KOSPI", string basDt = "20261218") =>
        new { basDt, srtnCd = code, isinCd = $"KR7{code}003", itmsNm = name, mrktCtg = market, clpr };

    private static DataGoKrClient DataGoKr(FakeHttpHandler handler, string? key = "test-only-key") =>
        new(new HttpClient(handler), Options.Create(new MarketDataOptions { DataGoKrServiceKey = key }));

    private static KoreaEximClient Exim(FakeHttpHandler handler, string? key = "test-only-key") =>
        new(new HttpClient(handler), Options.Create(new MarketDataOptions { KoreaEximAuthKey = key }));

    [Fact]
    public async Task DataGoKr_ParsesStocks_SkipsBadRows()
    {
        var handler = new FakeHttpHandler(_ => FakeHttpHandler.Json(DataGoKrJson(5,
            StockItem("900001", "가짜전자", "72000"),
            // 앞에 A가 붙은 코드, KOSDAQ GLOBAL → KOSDAQ
            StockItem("A900002", "가짜바이오", "1234.5", market: "KOSDAQ GLOBAL"),
            // 형식이 틀린 줄은 버린다: 코드 길이, 빈 이름, 가격이 숫자가 아님
            StockItem("12345", "짧은코드", "100"),
            StockItem("900003", " ", "100"),
            StockItem("900004", "가격없음", "abc"))));

        var result = await DataGoKr(handler).GetStockPricesAsync(Day, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Collection(result.Value!,
            q => Assert.Equal(new SecurityQuote("900001", "KR7900001003", "가짜전자", "KOSPI", 72000m, Day), q),
            q => Assert.Equal(("900002", "KOSDAQ", 1234.5m), (q.Code, q.Market, q.ClosePrice)));
        var request = Assert.Single(handler.Requests);
        Assert.StartsWith(DataGoKrClient.StockUrl, request.ToString());
        Assert.Contains("resultType=json", request.Query);
        Assert.Contains("basDt=20261218", request.Query);
    }

    [Fact]
    public async Task DataGoKr_EtfNumberPrice_AndPaging()
    {
        // 전체 1,500개 → 1,000개씩 두 페이지. ETF는 가격이 숫자로 오고 시장 칸이 없다
        var handler = new FakeHttpHandler(request =>
        {
            var page = FakeHttpHandler.Query(request, "pageNo");
            var item = new { basDt = "20261218", srtnCd = page == "1" ? "900101" : "900102", isinCd = "KR7900101001", itmsNm = "가짜 ETF " + page, clpr = 10050 };
            return FakeHttpHandler.Json(DataGoKrJson(1500, item));
        });

        var result = await DataGoKr(handler).GetEtfPricesAsync(Day, CancellationToken.None);

        Assert.Equal(new[] { "900101", "900102" }, result.Value!.Select(q => q.Code));
        Assert.All(result.Value!, q => Assert.Equal(("ETF", 10050m), (q.Market, q.ClosePrice)));
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.StartsWith(DataGoKrClient.EtfUrl, r.ToString()));
    }

    [Fact]
    public async Task DataGoKr_ErrorResponses_BecomeFailures()
    {
        // 잘못된 키: HTTP 403 + 글자 본문
        var forbidden = new FakeHttpHandler(_ => FakeHttpHandler.Text("SERVICE_KEY_IS_NOT_REGISTERED_ERROR", HttpStatusCode.Forbidden));
        var result = await DataGoKr(forbidden).GetStockPricesAsync(Day, CancellationToken.None);
        Assert.False(result.Success);
        Assert.Contains("403", result.Error);

        // HTTP 200이지만 XML 오류 본문
        var xml = new FakeHttpHandler(_ => FakeHttpHandler.Text("<OpenAPI_ServiceResponse><cmmMsgHeader/></OpenAPI_ServiceResponse>", HttpStatusCode.OK));
        Assert.False((await DataGoKr(xml).GetStockPricesAsync(Day, CancellationToken.None)).Success);

        // 오류 문구에 인증키가 들어가지 않는다
        Assert.DoesNotContain("test-only-key", result.Error);
    }

    [Fact]
    public async Task DataGoKr_FindLatestBaseDate_WalksBackToBusinessDay()
    {
        // 18일(오늘)은 아직 없음(빈 items ""), 17일은 데이터 없음 코드 03, 16일에 값이 있다
        var handler = new FakeHttpHandler(request => FakeHttpHandler.Query(request, "basDt") switch
        {
            "20261218" => FakeHttpHandler.Json("""{"response":{"header":{"resultCode":"00"},"body":{"numOfRows":1,"pageNo":1,"totalCount":0,"items":""}}}"""),
            "20261217" => FakeHttpHandler.Json("""{"response":{"header":{"resultCode":"03","resultMsg":"NODATA_ERROR"}}}"""),
            _ => FakeHttpHandler.Json(DataGoKrJson(2800, StockItem("900001", "가짜전자", "1", basDt: "20261216"))),
        });

        var result = await DataGoKr(handler).FindLatestBaseDateAsync(Day, CancellationToken.None);

        Assert.Equal(new DateOnly(2026, 12, 16), result.Value);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.Contains("numOfRows=1&", r.Query));
    }

    [Fact]
    public async Task DataGoKr_HugeTotalCount_DoesNotThrow_StopsAtPageLimit()
    {
        // int 범위를 넘는 totalCount도 예외 없이 처리하고, 페이지는 상한(20)까지만 부른다
        var handler = new FakeHttpHandler(_ => FakeHttpHandler.Json(
            """{"response":{"header":{"resultCode":"00"},"body":{"totalCount":99999999999999,"items":{"item":[{"basDt":"20261218","srtnCd":"900001","itmsNm":"가짜전자","mrktCtg":"KOSPI","clpr":"1"}]}}}}"""));

        var result = await DataGoKr(handler).GetStockPricesAsync(Day, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(20, handler.Requests.Count);
    }

    [Fact]
    public async Task Clients_UnexpectedHandlerErrors_BecomeKeyFreeFailures()
    {
        var handler = new FakeHttpHandler(_ => throw new InvalidOperationException("https://example.invalid/?serviceKey=test-only-key"));

        var stocks = await DataGoKr(handler).GetStockPricesAsync(Day, CancellationToken.None);
        var rates = await Exim(handler).GetAsync(Day, CancellationToken.None);

        Assert.False(stocks.Success);
        Assert.False(rates.Success);
        Assert.DoesNotContain("test-only-key", stocks.Error + rates.Error);
    }

    [Fact]
    public async Task DataGoKr_EncodesDecodingKeyOnce()
    {
        var handler = new FakeHttpHandler(_ => FakeHttpHandler.Json(DataGoKrJson(0)));

        await DataGoKr(handler, key: "ab+c/d==").GetStockPricesAsync(Day, CancellationToken.None);
        // 이미 % 변환된 Encoding 키는 두 번 바꾸지 않는다
        await DataGoKr(handler, key: "ab%2Bc").GetStockPricesAsync(Day, CancellationToken.None);

        Assert.Contains("serviceKey=ab%2Bc%2Fd%3D%3D&", handler.Requests[0].OriginalString);
        Assert.Contains("serviceKey=ab%2Bc&", handler.Requests[1].OriginalString);
    }

    [Fact]
    public async Task Exim_ParsesCommasAndUnits_FallsBackOverEmptyDays()
    {
        // 18일은 빈 배열(11시 전) → 17일 값을 쓴다
        var handler = new FakeHttpHandler(request => FakeHttpHandler.Query(request, "searchdate") == "20261218"
            ? FakeHttpHandler.Json("[]")
            : FakeHttpHandler.Json("""
                [
                  {"result":1,"cur_unit":"USD","deal_bas_r":"1,450.5","cur_nm":"미국 달러"},
                  {"result":1,"cur_unit":"JPY(100)","deal_bas_r":"935.12","cur_nm":"일본 옌"},
                  {"result":1,"cur_unit":"CNH","deal_bas_r":"199.3","cur_nm":"위안화"},
                  {"result":1,"cur_unit":"GBP","deal_bas_r":"1,900","cur_nm":"영국 파운드"},
                  {"result":1,"cur_unit":"EUR","deal_bas_r":"abc","cur_nm":"유로"}
                ]
                """));

        var result = await Exim(handler).GetLatestAsync(Day, CancellationToken.None);

        var day = new DateOnly(2026, 12, 17);
        Assert.Equal(
            new[] { new ExchangeRateQuote("USD", day, 1450.5m), new ExchangeRateQuote("JPY", day, 9.3512m), new ExchangeRateQuote("CNY", day, 199.3m) },
            result.Value);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.StartsWith(KoreaEximClient.Url, r.ToString()));
        Assert.Contains("data=AP01", handler.Requests[0].Query);
    }

    [Fact]
    public async Task Exim_ErrorResults_BecomeFailures()
    {
        // result 3 = 인증키 오류. 빈 배열처럼 이전 날로 넘어가지 않고 바로 실패
        var authError = new FakeHttpHandler(_ => FakeHttpHandler.Json("""[{"result":3,"cur_unit":null,"deal_bas_r":null}]"""));
        var result = await Exim(authError).GetLatestAsync(Day, CancellationToken.None);
        Assert.False(result.Success);
        Assert.Single(authError.Requests);

        var html = new FakeHttpHandler(_ => FakeHttpHandler.Text("<html>error</html>", HttpStatusCode.OK));
        Assert.False((await Exim(html).GetAsync(Day, CancellationToken.None)).Success);
    }

    [Fact]
    public async Task NoKeys_MakeNoRequests()
    {
        var handler = new FakeHttpHandler(_ => throw new InvalidOperationException("호출되면 안 된다"));

        Assert.False((await DataGoKr(handler, key: null).FindLatestBaseDateAsync(Day, CancellationToken.None)).Success);
        Assert.False((await DataGoKr(handler, key: " ").GetStockPricesAsync(Day, CancellationToken.None)).Success);
        Assert.False((await Exim(handler, key: "").GetLatestAsync(Day, CancellationToken.None)).Success);
        Assert.Empty(handler.Requests);
    }
}
