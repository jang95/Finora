using System.Globalization;
using System.Text.Json;

namespace Finora.Api.Services.MarketData;

// 외부 API JSON을 안전하게 읽는 도우미. 외부 응답은 믿지 않는다:
// 같은 칸이 문자열("72000")일 때도 숫자(72000)일 때도 있고, 칸이 없거나 빈 문자열일 수도 있다.
// 어느 경우든 예외 대신 null을 돌려주고, 쓰는 쪽이 그 줄을 건너뛴다
internal static class MarketJson
{
    // obj.name 칸의 값을 문자열로. 숫자면 그 숫자 글자 그대로("72000"). 없거나 객체·배열이면 null
    public static string? Text(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    // 금액 글자 → decimal. 쉼표("1,234.5")를 지우고, 서버 지역 설정과 상관없이 점(.)을 소수점으로 읽는다(InvariantCulture).
    // decimal.Parse를 그냥 쓰면 소수점이 쉼표인 나라 설정의 서버에서 값이 1000배가 될 수 있다
    public static decimal? Decimal(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var cleaned = text.Replace(",", "").Trim();
        return decimal.TryParse(cleaned, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    // "20261218" → 2026-12-18. 형식이 다르면 null
    public static DateOnly? Date(string? text) =>
        DateOnly.TryParseExact(text?.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    // 날짜 → "20261218" (요청 주소용)
    public static string Format(DateOnly date) => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
}
