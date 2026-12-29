using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Finora.Api.DTOs;
using Microsoft.EntityFrameworkCore;

namespace Finora.Api.Services.Ai;

// AI에 보낼 입력(AiInput) 만들기 (결정 D38).
// 숫자는 새로 계산하지 않고 화면에서 쓰는 기존 서비스(StatisticsService·SavingService·AccountService·StockService)를 그대로 부른다
// → 통계 화면과 AI가 보는 숫자가 같다. 모든 서비스가 Global Query Filter로 "현재 사용자 것"만 읽는다.
//
// 개인정보 최소화: 서비스 응답에서 집계값만 골라 AiInput에 옮긴다 (Compose). 이름·메모가 든 DTO(거래·계좌·종목·저금 목록)는 아예 부르지 않는다.
// 이 규칙은 AiApiTests가 "특이한 메모·이름을 넣고 입력 JSON에 그 글자가 없는지"로 고정한다.
public class AiInputBuilder(
    FinoraDbContext db,
    StatisticsService statistics,
    SavingService savings,
    AccountService accounts,
    StockService stocks,
    TimeProvider time)
{
    // 대상 달 포함 몇 달을 보낼지
    public const int MonthCount = 6;

    // 입력 JSON 변환 규칙. 미리보기 API와 실제 전송이 이 규칙 하나를 같이 써서 글자 하나까지 같다 (ToJson)
    // - Web: 속성 이름 camelCase
    // - UnicodeRanges.All: 한글을 \uXXXX로 바꾸지 않는다 (사람이 읽기 쉽고 토큰도 덜 든다)
    // - JsonStringEnumConverter: 요일을 숫자 대신 "Monday"로
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ToJson(AiInput input) => JsonSerializer.Serialize(input, JsonOptions);

    // year·month는 호출하는 쪽(AiReportService)이 이미 검사했다 (미래 달이 아님)
    public async Task<AiInput> BuildAsync(int year, int month, CancellationToken cancellationToken)
    {
        var today = KoreaTime.Today(time);
        var targetStart = new DateOnly(year, month, 1);
        var targetEnd = targetStart.AddMonths(1).AddDays(-1);
        // 이번 달(진행 중)이면 모든 값을 오늘까지로 계산한다. 요일 평균의 분모에 아직 오지 않은 날이 들어가지 않고,
        // 미리 적어 둔 미래 날짜 기록(예정 지출 등)도 빠져서 "오늘까지의 현황"으로 일관된다.
        // 통계 화면의 월 기간은 말일까지라 미래 날짜 기록이 있으면 숫자가 조금 다를 수 있다 (결정 D38)
        var targetTo = targetEnd < today ? targetEnd : today;
        var firstStart = targetStart.AddMonths(-(MonthCount - 1));
        var previousStart = targetStart.AddMonths(-1);
        var previousEnd = targetStart.AddDays(-1);

        // 1) 달마다 수입·지출·저축률 (거래 없는 달도 0으로 채워져 온다)
        var monthly = Value(await statistics.GetMonthlyTotalsAsync(firstStart, targetTo, cancellationToken));

        // 2) 달마다 저금 (결정 D24의 기간 저금). 6번 부르지만 각각 SQL 몇 번이라 가볍다
        var netSaved = new List<decimal>(MonthCount);
        for (var i = 0; i < MonthCount; i++)
        {
            var start = firstStart.AddMonths(i);
            var end = start.AddMonths(1).AddDays(-1);
            var summary = Value(await savings.GetSummaryAsync(start, end < targetTo ? end : targetTo, cancellationToken));
            netSaved.Add(summary.NetSaved);
        }

        // 3) 달마다 거래 수 (데이터가 적은지 AI가 알 수 있게). 이체는 수입·지출이 아니라 세지 않는다
        var counts = await db.Transactions
            .Where(t => t.Date >= firstStart && t.Date <= targetTo && t.Type != TransactionType.Transfer)
            .GroupBy(t => new { t.Date.Year, t.Date.Month })
            .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() })
            .ToDictionaryAsync(x => (x.Year, x.Month), x => x.Count, cancellationToken);

        // 4) 대분류별 지출 (대상 달, 직전 달)
        var targetCategories = Value(await statistics.GetCategoryExpensesAsync(targetStart, targetTo, null, cancellationToken, includeExcluded: true));
        var previousCategories = Value(await statistics.GetCategoryExpensesAsync(previousStart, previousEnd, null, cancellationToken, includeExcluded: true));

        // 5) 요일별 평균 (대상 달, 오늘까지)
        var weekdays = Value(await statistics.GetWeekdayAveragesAsync(targetStart, targetTo, cancellationToken));

        // 6) 직전 달 말·대상 달 말 자산 (결정 D36). 오늘 이후 달은 서비스가 빼고 준다
        var assets = Value(await accounts.GetHistoryAsync(previousStart, targetTo, cancellationToken));

        // 7) 지금 투자 평가손익률 (합계 하나)
        var stockSummary = await stocks.GetSummaryAsync(cancellationToken);

        return Compose(targetStart, targetEnd >= today, monthly, netSaved, counts, targetCategories, previousCategories, weekdays, assets, stockSummary);
    }

    // 서비스 응답 → AiInput. DB를 보지 않는 순수 함수라 같은 값을 넣으면 항상 같은 결과가 나온다.
    // 여기서 고른 필드만 AI로 간다 — 새 필드를 넣을 때 이름·메모가 섞이지 않는지 확인한다
    internal static AiInput Compose(
        DateOnly targetStart,
        bool isMonthInProgress,
        List<MonthlyTotalResponse> monthly,
        List<decimal> netSaved,
        Dictionary<(int Year, int Month), int> counts,
        List<CategoryExpenseResponse> targetCategories,
        List<CategoryExpenseResponse> previousCategories,
        List<WeekdayAverageResponse> weekdays,
        List<AssetHistoryResponse> assets,
        StockSummaryResponse stockSummary)
    {
        var months = monthly
            .Select((m, i) => new AiMonthInput(
                MonthKey(m.Year, m.Month),
                counts.GetValueOrDefault((m.Year, m.Month)),
                m.Income,
                m.Expense,
                m.SavingRate,
                netSaved[i],
                // 저금 후 남은 돈 = 가계부 합계(수입 − 지출) − 이번 달 저금 (SavingsSummaryResponse 설명과 같은 식)
                m.Income - m.Expense - netSaved[i]))
            .ToList();

        return new AiInput(
            MonthKey(targetStart.Year, targetStart.Month),
            isMonthInProgress,
            "KRW",
            months,
            new AiCategoriesInput(Categories(targetCategories), Categories(previousCategories)),
            weekdays.Select(w => new AiWeekdayInput(w.Weekday, w.Average)).ToList(),
            assets.Select(a => new AiAssetPointInput(a.Month, a.Date, a.AccountTotal, a.SavingTotal, a.StockTotal, a.TotalAssets)).ToList(),
            new AiInvestmentInput(stockSummary.ReturnRate));

        static List<AiCategoryAmountInput> Categories(List<CategoryExpenseResponse> items) =>
            items.Select(c => new AiCategoryAmountInput(c.CategoryName, c.Amount, c.Ratio)).ToList();
    }

    private static string MonthKey(int year, int month) =>
        new DateOnly(year, month, 1).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    // 서비스 결과에서 값을 꺼낸다. 날짜 범위는 이미 검사해서 오류가 날 수 없다 — 나면 코드 실수이므로 예외(500)
    private static T Value<T>(ServiceResult<T> result) =>
        result.Value ?? throw new InvalidOperationException("AI 입력을 만드는 중 통계 조회가 실패했습니다.");
}
