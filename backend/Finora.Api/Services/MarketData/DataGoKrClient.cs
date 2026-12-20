using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Finora.Api.Services.MarketData;

// 공공데이터포털 금융위원회 시세 API (결정 D37). 국내 상장 주식·ETF의 하루 종가와 종목 목록을 함께 받는다.
//   주식: GetStockSecuritiesInfoService_V3/getStockPriceInfo_V3 (KOSPI·KOSDAQ·KONEX)
//   ETF:  GetSecuritiesProductInfoService_V3/getETFPriceInfo_V3
// 값은 다음 영업일 13시 이후에 올라온다 (전일 종가). 그래서 "가장 최근 영업일"을 먼저 찾고 그 날짜로 전체를 받는다.
//
// typed HttpClient: 생성자로 HttpClient를 받는 클래스. Program.cs의 AddHttpClient<DataGoKrClient>()가 등록한다.
//   HttpClient를 직접 new로 만들면 연결(소켓)을 제대로 재사용하지 못하거나 DNS 변경을 놓친다.
//   IHttpClientFactory(AddHttpClient가 쓰는 공장)가 연결을 모아 두고 재사용하며, 타임아웃 같은 설정을 한 곳에서 정한다.
//   테스트에서는 HttpClient에 가짜 처리기(HttpMessageHandler)를 끼워 실제 인터넷 없이 응답을 흉내 낸다.
public partial class DataGoKrClient(HttpClient http, IOptions<MarketDataOptions> options)
{
    public const string StockUrl = "https://apis.data.go.kr/1160100/GetStockSecuritiesInfoService_V3/getStockPriceInfo_V3";
    public const string EtfUrl = "https://apis.data.go.kr/1160100/GetSecuritiesProductInfoService_V3/getETFPriceInfo_V3";

    // 한 번에 받는 줄 수. 주식 약 2,800개 + ETF 약 1,000개라 몇 페이지면 끝난다
    private const int PageSize = 1000;
    // 혹시 totalCount가 터무니없이 크게 와도 끝없이 부르지 않게 막는 상한 (20 × 1000 = 2만 종목)
    private const int MaxPages = 20;
    // 연휴가 길어도 이 안에는 영업일이 있다
    public const int MaxLookbackDays = 10;

    private readonly MarketDataOptions _options = options.Value;

    // startDate(보통 MarketDataSchedule.ExpectedLatestPriceDate)부터 하루씩 거슬러 가며 값이 있는 첫 날(가장 최근 영업일)을 찾는다.
    // 줄 1개만 요청해 가볍게 확인한다
    public async Task<MarketFetchResult<DateOnly>> FindLatestBaseDateAsync(DateOnly startDate, CancellationToken cancellationToken)
    {
        for (var i = 0; i < MaxLookbackDays; i++)
        {
            var date = startDate.AddDays(-i);
            var page = await GetPageAsync(StockUrl, date, pageNo: 1, numOfRows: 1, cancellationToken);
            if (!page.Success) return MarketFetchResult<DateOnly>.Fail(page.Error!);
            if (page.Value!.TotalCount > 0) return MarketFetchResult<DateOnly>.Ok(date);
        }
        return MarketFetchResult<DateOnly>.Fail($"최근 {MaxLookbackDays}일 안에 주식 시세가 없습니다.");
    }

    // 그날 국내 주식 전체 종가
    public Task<MarketFetchResult<List<SecurityQuote>>> GetStockPricesAsync(DateOnly baseDate, CancellationToken cancellationToken) =>
        GetAllAsync(StockUrl, baseDate, isEtf: false, cancellationToken);

    // 그날 ETF 전체 종가 (응답에 시장 구분이 없어서 Market = "ETF")
    public Task<MarketFetchResult<List<SecurityQuote>>> GetEtfPricesAsync(DateOnly baseDate, CancellationToken cancellationToken) =>
        GetAllAsync(EtfUrl, baseDate, isEtf: true, cancellationToken);

    // totalCount까지 페이지를 넘기며 모두 받는다. 형식이 이상한 줄은 버린다
    private async Task<MarketFetchResult<List<SecurityQuote>>> GetAllAsync(string url, DateOnly baseDate, bool isEtf, CancellationToken cancellationToken)
    {
        var result = new List<SecurityQuote>();
        for (var pageNo = 1; pageNo <= MaxPages; pageNo++)
        {
            var page = await GetPageAsync(url, baseDate, pageNo, PageSize, cancellationToken);
            if (!page.Success) return MarketFetchResult<List<SecurityQuote>>.Fail(page.Error!);

            foreach (var item in page.Value!.Items)
                if (ToQuote(item, baseDate, isEtf) is { } quote) result.Add(quote);

            // 이번 페이지가 비었거나 마지막 페이지까지 받았으면 끝
            if (page.Value.Items.Count == 0 || pageNo * PageSize >= page.Value.TotalCount) break;
        }
        return MarketFetchResult<List<SecurityQuote>>.Ok(result);
    }

    private record Page(int TotalCount, List<JsonElement> Items);

    // 한 페이지 요청. 키가 없으면 아무 요청도 하지 않고 실패로 돌려준다
    private async Task<MarketFetchResult<Page>> GetPageAsync(string url, DateOnly baseDate, int pageNo, int numOfRows, CancellationToken cancellationToken)
    {
        if (!_options.HasDataGoKrKey) return MarketFetchResult<Page>.Fail("공공데이터포털 인증키가 설정되지 않았습니다.");

        var requestUri = $"{url}?serviceKey={EncodeKey(_options.DataGoKrServiceKey!)}&resultType=json" +
            $"&numOfRows={numOfRows}&pageNo={pageNo}&basDt={MarketJson.Format(baseDate)}";
        try
        {
            using var response = await http.GetAsync(requestUri, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            // 잘못된 키는 HTTP 403 + XML/글자 본문으로 온다. 본문은 로그에 남기지 않는다 (요청 정보가 섞일 수 있음)
            if (!response.IsSuccessStatusCode) return MarketFetchResult<Page>.Fail($"공공데이터포털 응답 오류 (HTTP {(int)response.StatusCode})");
            return ParsePage(body);
        }
        catch (HttpRequestException e)
        {
            // 응답이 너무 크면(MaxResponseContentBufferSize, Program.cs) 이것도 HttpRequestException이다
            return MarketFetchResult<Page>.Fail($"공공데이터포털 연결 실패 ({e.HttpRequestError})");
        }
        // 키에 이상한 글자가 있어 주소가 깨지는 경우 등. 예외 문구에 주소(키)가 들어갈 수 있으므로 문구를 쓰지 않는다
        catch (Exception e) when (e is UriFormatException or InvalidOperationException)
        {
            return MarketFetchResult<Page>.Fail($"공공데이터포털 요청을 만들 수 없습니다 ({e.GetType().Name}).");
        }
        // HttpClient 타임아웃(30초)은 TaskCanceledException으로 온다. 앱이 멈추는 중(cancellationToken)이면 그대로 던져서 끝낸다
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return MarketFetchResult<Page>.Fail("공공데이터포털 응답 시간 초과");
        }
    }

    private static MarketFetchResult<Page> ParsePage(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (!root.TryGetProperty("response", out var response))
                return MarketFetchResult<Page>.Fail("공공데이터포털 응답 형식이 다릅니다.");

            var resultCode = response.TryGetProperty("header", out var header) ? MarketJson.Text(header, "resultCode") : null;
            // "03" = 데이터 없음 (휴일 등). 오류가 아니라 빈 페이지로 본다
            if (resultCode == "03") return MarketFetchResult<Page>.Ok(new Page(0, []));
            if (resultCode != "00") return MarketFetchResult<Page>.Fail($"공공데이터포털 오류 코드 {Truncate(resultCode)}");

            if (!response.TryGetProperty("body", out var responseBody)) return MarketFetchResult<Page>.Fail("공공데이터포털 응답에 body가 없습니다.");
            // (int)로 바로 바꾸면 터무니없이 큰 값에서 OverflowException이 난다 → 0 ~ int.MaxValue로 자른다 (페이지 수는 MaxPages가 막는다)
            var rawCount = MarketJson.Decimal(MarketJson.Text(responseBody, "totalCount")) ?? 0;
            var totalCount = rawCount <= 0 ? 0 : rawCount >= int.MaxValue ? int.MaxValue : (int)rawCount;

            // 결과가 없으면 items가 빈 문자열("")로 오기도 한다. 한 줄이면 배열 대신 객체 하나로 올 수도 있다
            var items = new List<JsonElement>();
            if (responseBody.TryGetProperty("items", out var itemsElement)
                && itemsElement.ValueKind == JsonValueKind.Object
                && itemsElement.TryGetProperty("item", out var item))
            {
                // Clone: document를 Dispose해도 값을 계속 쓸 수 있게 복사한다
                if (item.ValueKind == JsonValueKind.Array) items.AddRange(item.EnumerateArray().Select(x => x.Clone()));
                else if (item.ValueKind == JsonValueKind.Object) items.Add(item.Clone());
            }
            return MarketFetchResult<Page>.Ok(new Page(totalCount, items));
        }
        catch (JsonException)
        {
            // HTTP 200이어도 오류는 XML로 올 수 있다
            return MarketFetchResult<Page>.Fail("공공데이터포털 응답이 JSON이 아닙니다.");
        }
    }

    // 응답 한 줄 → SecurityQuote. 형식이 하나라도 틀리면 null (그 종목만 건너뛴다)
    private static SecurityQuote? ToQuote(JsonElement item, DateOnly baseDate, bool isEtf)
    {
        var code = MarketJson.Text(item, "srtnCd")?.Trim().ToUpperInvariant();
        // 일부 응답은 앞에 "A"를 붙인 7자리(A005930)로 준다
        if (code is { Length: 7 } && code[0] == 'A') code = code[1..];
        if (code is null || !CodePattern().IsMatch(code)) return null;

        var name = MarketJson.Text(item, "itmsNm")?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100 || name.Any(char.IsControl)) return null;

        var market = isEtf ? "ETF" : NormalizeMarket(MarketJson.Text(item, "mrktCtg"));
        if (market is null) return null;

        var close = MarketJson.Decimal(MarketJson.Text(item, "clpr"));
        if (close is not { } price || price < 0 || price >= 1_000_000_000_000m) return null;

        // 날짜 칸이 요청한 날과 다르면 버린다 (다른 날 값이 섞이지 않게)
        var date = MarketJson.Date(MarketJson.Text(item, "basDt"));
        if (date is not null && date != baseDate) return null;

        var isin = MarketJson.Text(item, "isinCd")?.Trim().ToUpperInvariant();
        if (isin is null || !IsinPattern().IsMatch(isin)) isin = null;

        return new SecurityQuote(code, isin, name, market, Math.Round(price, 2, MidpointRounding.AwayFromZero), baseDate);
    }

    // "KOSDAQ GLOBAL"처럼 붙은 이름도 큰 시장 이름으로 맞춘다. 모르는 시장은 null
    private static string? NormalizeMarket(string? market)
    {
        var value = market?.Trim().ToUpperInvariant() ?? "";
        if (value.StartsWith("KOSPI")) return "KOSPI";
        if (value.StartsWith("KOSDAQ")) return "KOSDAQ";
        if (value.StartsWith("KONEX")) return "KONEX";
        return null;
    }

    // 포털은 "Encoding"(이미 % 변환됨)과 "Decoding"(원래 글자) 키를 둘 다 준다. Decoding 키를 넣는 것이 원칙이지만,
    // Encoding 키를 넣었으면(% 포함) 두 번 변환하지 않고 그대로 쓴다
    private static string EncodeKey(string key) => key.Contains('%') ? key.Trim() : Uri.EscapeDataString(key.Trim());

    private static string Truncate(string? text) => text is null ? "(없음)" : text.Length > 20 ? text[..20] : text;

    // [GeneratedRegex]: 정규식을 실행할 때마다 해석하지 않고 빌드할 때 C# 코드로 미리 만든다 (partial 메서드)
    // 단축코드: 영문 대문자·숫자 6자리 (최근 상장 종목은 0001A0처럼 영문이 섞인다)
    [GeneratedRegex("^[0-9A-Z]{6}$")]
    private static partial Regex CodePattern();

    [GeneratedRegex("^[A-Z]{2}[0-9A-Z]{10}$")]
    private static partial Regex IsinPattern();
}
