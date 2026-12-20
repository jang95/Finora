using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Finora.Api.Services.MarketData;

// 한국수출입은행 현재환율 API (결정 D37). 그날 은행 고시 매매기준율(deal_bas_r)을 받는다.
//   https://oapi.koreaexim.go.kr/site/program/financial/exchangeJSON?authkey=키&searchdate=YYYYMMDD&data=AP01
// 주말·공휴일·오전 11시 전에는 빈 배열이 온다 → 하루씩 거슬러 가며 값이 있는 날을 찾는다.
// typed HttpClient 설명은 DataGoKrClient 참고
public class KoreaEximClient(HttpClient http, IOptions<MarketDataOptions> options)
{
    public const string Url = "https://oapi.koreaexim.go.kr/site/program/financial/exchangeJSON";
    public const int MaxLookbackDays = 10;

    // 수출입은행 통화 표기 → Finora 통화 (Stock.Currency와 같은 목록). 나누는 수: 100 단위 고시면 100
    // 위안화는 역외 위안(CNH)으로 고시되어 우리 CNY로 쓴다
    private static readonly Dictionary<string, (string Currency, decimal Unit)> Units = new()
    {
        ["USD"] = ("USD", 1),
        ["JPY(100)"] = ("JPY", 100),
        ["EUR"] = ("EUR", 1),
        ["CNH"] = ("CNY", 1),
        ["CNY"] = ("CNY", 1),
        ["HKD"] = ("HKD", 1),
    };

    private readonly MarketDataOptions _options = options.Value;

    // today부터 거슬러 가며 값이 있는 첫 날의 환율 목록
    public async Task<MarketFetchResult<List<ExchangeRateQuote>>> GetLatestAsync(DateOnly today, CancellationToken cancellationToken)
    {
        for (var i = 0; i < MaxLookbackDays; i++)
        {
            var result = await GetAsync(today.AddDays(-i), cancellationToken);
            if (!result.Success || result.Value!.Count > 0) return result;
        }
        return MarketFetchResult<List<ExchangeRateQuote>>.Fail($"최근 {MaxLookbackDays}일 안에 환율이 없습니다.");
    }

    // 그날 환율. 값이 없는 날(주말 등)은 빈 목록
    public async Task<MarketFetchResult<List<ExchangeRateQuote>>> GetAsync(DateOnly date, CancellationToken cancellationToken)
    {
        if (!_options.HasKoreaEximKey) return Fail("한국수출입은행 인증키가 설정되지 않았습니다.");

        var requestUri = $"{Url}?authkey={Uri.EscapeDataString(_options.KoreaEximAuthKey!.Trim())}&searchdate={MarketJson.Format(date)}&data=AP01";
        try
        {
            using var response = await http.GetAsync(requestUri, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode) return Fail($"수출입은행 응답 오류 (HTTP {(int)response.StatusCode})");
            return Parse(body, date);
        }
        catch (HttpRequestException e)
        {
            return Fail($"수출입은행 연결 실패 ({e.HttpRequestError})");
        }
        // 주소가 깨지는 경우 등 (DataGoKrClient와 같은 이유로 예외 문구는 쓰지 않는다)
        catch (Exception e) when (e is UriFormatException or InvalidOperationException)
        {
            return Fail($"수출입은행 요청을 만들 수 없습니다 ({e.GetType().Name}).");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Fail("수출입은행 응답 시간 초과");
        }
    }

    private static MarketFetchResult<List<ExchangeRateQuote>> Parse(string body, DateOnly date)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return Fail("수출입은행 응답 형식이 다릅니다.");

            var rates = new List<ExchangeRateQuote>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                // result: 1 성공, 2 요청 값 오류, 3 인증키 오류, 4 하루 요청 한도 초과
                var result = MarketJson.Text(item, "result");
                if (result != "1") return Fail(result switch
                {
                    "2" => "수출입은행 요청 값 오류 (result 2)",
                    "3" => "수출입은행 인증키 오류 (result 3)",
                    "4" => "수출입은행 하루 요청 한도 초과 (result 4)",
                    _ => "수출입은행 응답 오류",
                });

                var unit = MarketJson.Text(item, "cur_unit")?.Trim().ToUpperInvariant();
                if (unit is null || !Units.TryGetValue(unit, out var target)) continue;
                // "1,234.5" → 1234.5. 0 이하·터무니없는 값은 버린다
                if (MarketJson.Decimal(MarketJson.Text(item, "deal_bas_r")) is not { } raw || raw <= 0 || raw >= 10_000_000m) continue;
                rates.Add(new ExchangeRateQuote(target.Currency, date, Math.Round(raw / target.Unit, 6, MidpointRounding.AwayFromZero)));
            }
            // 같은 통화가 두 번 오면(CNH와 CNY 등) 처음 것만
            return MarketFetchResult<List<ExchangeRateQuote>>.Ok(rates.DistinctBy(r => r.Currency).ToList());
        }
        catch (JsonException)
        {
            return Fail("수출입은행 응답이 JSON이 아닙니다.");
        }
    }

    private static MarketFetchResult<List<ExchangeRateQuote>> Fail(string error) => MarketFetchResult<List<ExchangeRateQuote>>.Fail(error);
}
