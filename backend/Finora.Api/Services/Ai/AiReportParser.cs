using System.Text.Json;
using Finora.Api.DTOs;

namespace Finora.Api.Services.Ai;

// AI에 주는 지시(시스템 프롬프트)·답 모양(JSON Schema)과, 받은 답의 검사 (결정 D38). 두 공급자(Ollama·Claude)가 같은 것을 쓴다 (결정 D39).
public static class AiReportParser
{
    // 필드별 최대 길이·개수 (AiReportContent 설명과 같다)
    public const int SummaryMax = 400;
    public const int TitleMax = 40;
    public const int DetailMax = 200;
    public const int CategoryMax = 50;
    public const int CommentMax = 200;
    public const int SuggestionMax = 150;
    public const int ItemsMax = 5;

    // 시스템 프롬프트: AI의 역할과 지켜야 할 규칙. 사용자 데이터는 여기 넣지 않고 사용자 메시지(입력 JSON)로 따로 보낸다
    public const string SystemPrompt = """
        당신은 가족이 함께 쓰는 가계부 앱 "Finora"의 월간 분석가입니다.
        사용자 메시지로 한 사람의 가계부 집계 데이터(JSON)가 주어집니다. 금액 단위는 원(KRW)입니다.

        데이터 설명:
        - targetMonth: 분석할 달. isMonthInProgress가 true면 아직 끝나지 않은 달이라 오늘까지의 값입니다.
        - months: 분석할 달을 포함한 최근 6개월. income(수입), expense(지출), savingRate(저축률 %, 수입이 없으면 null),
          netSaved(그달 저금 = 입금 + 이자 − 출금), remainingAfterSaving(수입 − 지출 − 저금), transactionCount(수입·지출 기록 수).
        - categories: 분석할 달(targetMonth)과 직전 달(previousMonth)의 대분류별 지출과 비율(%).
        - weekdayAverages: 분석할 달의 요일별 하루 평균 지출.
        - assets: 직전 달 말과 분석할 달 말의 계좌·저금·주식(매입금액 기준) 합계.
        - investment.returnRate: 오늘 기준 보유 주식 전체의 평가손익률(%). null이면 알 수 없음.

        규칙:
        - 주어진 숫자만 근거로 말합니다. 없는 숫자를 만들거나 추측하지 않습니다. 계산이 필요하면 주어진 값으로 간단히만 합니다.
        - 특정 금융상품·종목·코인의 매수·매도·가입을 권하지 않습니다. 지출·저축 습관 관점의 일반적인 제안만 합니다.
        - 기록이 거의 없거나 비교할 달이 비어 있으면, 데이터가 적어서 판단이 어렵다고 솔직하게 말합니다.
        - "지난달"·"전월"과 비교할 때는 months에서 분석할 달 바로 앞의 달 하나와만 비교합니다. 더 이전 달을 지난달이라고 하지 않습니다.
        - spending의 comment는 금액만 다시 말하지 않습니다. 지난달(categories.previousMonth)보다 얼마나 늘었는지·줄었는지와 실천할 수 있는 점을 함께 씁니다.
        - assets는 각 달 말일 기준 계좌·저금·주식(매입금액 기준) 합계라서, 앱 자산 화면의 "오늘 기준 총자산"과 다를 수 있습니다. 자산 금액을 말할 때는 "10월 말 기준"처럼 어느 달 말 기준인지 함께 씁니다.
        - 어떤 카테고리가 한 달에 없거나 0원이면 기록을 안 했을 수도 있습니다. 그것만으로 "절약했다"고 칭찬하지 않습니다.
        - 요일별 평균은 큰 지출 한두 건(예: 월세)만으로도 크게 달라집니다. 패턴이 뚜렷하지 않으면 "주말에 지출이 몰린다" 같은 습관으로 단정하지 않습니다.
        - 짧고 친근한 존댓말(해요체)로, 한국어로 씁니다. 금액은 "123,000원"처럼 씁니다.
        - summary는 400자 이내, highlights는 최대 5개(title 40자·detail 200자 이내),
          spending은 최대 5개(category는 데이터의 카테고리 이름 그대로, comment 200자 이내), suggestions는 최대 5개(각 150자 이내)입니다.
        """;

    // 구조화 출력용 JSON Schema. 모든 object에 additionalProperties: false, 모든 필드 required (구조화 출력의 요구 사항).
    // 글자 수 제한은 Schema 대신 description과 시스템 프롬프트로 알려 주고, 받은 뒤 Parse에서 다시 맞춘다
    public static readonly IReadOnlyDictionary<string, JsonElement> Schema = BuildSchema();

    private static Dictionary<string, JsonElement> BuildSchema()
    {
        // 익명 객체 → JsonElement. SDK가 Schema를 Dictionary<string, JsonElement>로 받는다
        var schema = new
        {
            type = "object",
            additionalProperties = false,
            required = new[] { "summary", "highlights", "spending", "suggestions" },
            properties = new Dictionary<string, object>
            {
                ["summary"] = new { type = "string", description = "이번 달 전체 요약 (400자 이내)" },
                ["highlights"] = new
                {
                    type = "array",
                    description = "눈에 띄는 점 (최대 5개)",
                    items = new
                    {
                        type = "object",
                        additionalProperties = false,
                        required = new[] { "title", "detail" },
                        properties = new
                        {
                            title = new { type = "string", description = "40자 이내" },
                            detail = new { type = "string", description = "200자 이내" },
                        },
                    },
                },
                ["spending"] = new
                {
                    type = "array",
                    description = "카테고리별 지출 의견 (최대 5개)",
                    items = new
                    {
                        type = "object",
                        additionalProperties = false,
                        required = new[] { "category", "comment" },
                        properties = new
                        {
                            category = new { type = "string", description = "데이터의 카테고리 이름" },
                            comment = new { type = "string", description = "200자 이내" },
                        },
                    },
                },
                ["suggestions"] = new
                {
                    type = "array",
                    description = "지출·저축 습관 제안 (최대 5개, 각 150자 이내)",
                    items = new { type = "string" },
                },
            },
        };
        var element = JsonSerializer.SerializeToElement(schema);
        return element.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
    }

    // AI 답(JSON 문자열) → AiReportContent. 모양이 틀리면 null (저장하지 않고 실패로 처리한다).
    // 구조화 출력이라 보통은 모양이 맞지만, 길이 초과·잘린 답·서버 변경에 대비해 받은 쪽에서도 한 번 더 확인한다.
    // - JSON이 아니거나, 필드가 없거나, 타입이 다르거나, summary가 비어 있으면 → null
    // - 글자 수·개수가 넘치면 → 잘라서 맞춘다 (모델이 글자 수를 정확히 세지 못해 조금 넘는 일이 흔하다. 그 때문에 전체를 버리면 비용만 든다)
    public static AiReportContent? Parse(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var summary = ReadString(root, "summary", SummaryMax);
            if (string.IsNullOrEmpty(summary)) return null;

            var highlights = ReadArray(root, "highlights", item =>
            {
                var title = ReadString(item, "title", TitleMax);
                var detail = ReadString(item, "detail", DetailMax);
                return string.IsNullOrEmpty(title) || detail is null ? null : new AiHighlight(title, detail);
            });
            var spending = ReadArray(root, "spending", item =>
            {
                var category = ReadString(item, "category", CategoryMax);
                var comment = ReadString(item, "comment", CommentMax);
                return string.IsNullOrEmpty(category) || string.IsNullOrEmpty(comment) ? null : new AiSpendingComment(category, comment);
            });
            var suggestions = ReadArray(root, "suggestions", item =>
                item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString())
                    ? Truncate(item.GetString()!.Trim(), SuggestionMax)
                    : null);
            if (highlights is null || spending is null || suggestions is null) return null;

            return new AiReportContent(summary, highlights, spending, suggestions);
        }
        // JsonException: JSON 문법이 틀림 / InvalidOperationException: 기대한 타입이 아님 (GetString을 숫자에 부름 등)
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // 문자열 필드. 없거나 문자열이 아니면 null
    private static string? ReadString(JsonElement parent, string name, int max) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? Truncate(value.GetString()!.Trim(), max)
            : null;

    // 배열 필드. 배열이 아니면 null(실패). 항목 중 모양이 틀린 것(read가 null)은 건너뛰고 앞에서 5개까지
    // Func<JsonElement, T?>: "JsonElement를 받아 T를 돌려주는 함수"를 값으로 넘긴다 (TypeScript의 (item: JsonElement) => T | null)
    private static List<T>? ReadArray<T>(JsonElement parent, string name, Func<JsonElement, T?> read) where T : class
    {
        if (!parent.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) return null;
        return array.EnumerateArray().Select(read).OfType<T>().Take(ItemsMax).ToList();
    }

    // 글자 수 초과면 잘라서 끝에 "…"를 붙인다. 문자열 길이(Length)는 한글 한 글자도 1이다
    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..(max - 1)] + "…";
}
