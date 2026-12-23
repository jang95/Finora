using System.Globalization;
using System.Text.RegularExpressions;
using Finora.Api.DTOs;

namespace Finora.Api.Services.Ai;

// AI 답의 숫자를 입력 집계와 맞춰 보는 검사 (결정 D39). 두 공급자 모두에 적용한다.
// 작은 로컬 모델은 숫자를 잘못 옮기거나 지어낼 수 있다 (시험에서 Qwen 3.5 9B가 없는 "500만 원"을 만들었다).
// 가계부 분석에서 틀린 금액은 없는 것보다 해롭기 때문에, 확인할 수 없는 숫자가 든 문장은 보여 주지 않는다.
//
// 1) 답의 글에서 "금액"(…원, …만 원, …억 원)과 "비율"(…%)을 찾는다. 다른 숫자(2026년, 6개월, 3번)는 보지 않는다.
// 2) 입력(AiInput)으로 "나올 수 있는 값" 목록을 만든다. 아무 두 값이나 빼고 나누면 거의 모든 숫자가 우연히 맞아 버리므로,
//    "서로 관계있는 값끼리"의 계산만 넣는다:
//    - 금액: 입력값 그대로 / 같은 항목(수입·지출·저금·남은 돈)의 달 사이 차이와 6개월 평균(기록이 있는 달만의 평균도) /
//            한 달 안의 수입 − 지출, 수입 − 지출 − 저금 / 같은 카테고리의 이번 달·지난달 차이와 합 / 같은 자산 항목의 두 시점 차이
//    - 비율: 입력값(저축률·카테고리 비율·수익률) / 위 짝들의 변화율 (a − b) / b × 100 /
//            그달 수입·지출에 대한 비중, 그 시점 자산 합계에 대한 비중 / 같은 항목 비율의 차이(%p: 저축률끼리, 같은 카테고리 비율끼리)
// 3) 허용 오차: "98만 원"처럼 만 원 단위로 쓰면 적힌 자리의 절반(98만 → ±5,000원, 14.2만 → ±500원),
//    "120,000원"처럼 원으로 다 쓰면 끝의 0 개수로 반올림 자리를 보고 그 절반(최대 ±5,000원, 끝이 0이 아니면 ±1원),
//    비율은 소수로 쓰면 ±0.1, 정수로 쓰면 ±0.5.
// 4) 결과: 눈에 띄는 점·지출 의견·제안 중 확인 못 한 숫자가 있는 항목은 뺀다. 요약(summary)에 있으면 분석 전체를 실패로 한다.
//
// 금액 비교는 decimal로 한다 (결정 D4. 소수 오차 없이 정확히)
public static class AiNumberVerifier
{
    // 검사 결과. Content가 null이면 요약의 숫자를 확인하지 못해 실패. 로그에는 개수만 남긴다
    public record Result(AiReportContent? Content, int CheckedNumbers, int DroppedItems);

    // 금액: "3,120,000원", "98만 원", "14.2만원", "1억 2,000만 원", "5천 원"
    //   (?:숫자 단위)* 숫자? 원 — 단위(억·천만·만·천)가 붙은 덩어리 여러 개 + 마지막 숫자 + "원"
    //   (?<![\d.,]) : 앞 글자가 숫자가 아닐 때만 시작 (숫자 중간부터 잡지 않게)
    private static readonly Regex AmountPattern = new(
        @"(?<![\d.,])(?<expr>(?:\d[\d,]*(?:\.\d+)?\s*(?:억|천만|만|천)\s*)*(?:\d[\d,]*(?:\.\d+)?)?)\s*원",
        RegexOptions.Compiled);

    // 금액 안의 덩어리 하나: 숫자 + (단위)
    private static readonly Regex AmountPartPattern = new(@"(?<num>\d[\d,]*(?:\.(?<frac>\d+))?)\s*(?<unit>억|천만|만|천)?", RegexOptions.Compiled);

    // 비율: "20.0%", "35 %", "5.2%p"(%p도 %로 잡힌다), "12퍼센트"
    private static readonly Regex PercentPattern = new(@"(?<![\d.,])(?<num>\d[\d,]*(?:\.(?<frac>\d+))?)\s*(?:%|퍼센트)", RegexOptions.Compiled);

    // 원으로 다 쓴 금액의 최대 허용 오차 (끝의 0이 많아도 이보다 넓히지 않는다)
    private const decimal MaxWonTolerance = 5_000m;

    public static Result Verify(AiReportContent content, AiInput input)
    {
        var allowed = new AllowedValues(input);
        var checkedNumbers = 0;

        bool Ok(string text)
        {
            foreach (var number in Extract(text))
            {
                checkedNumbers++;
                if (!allowed.Contains(number)) return false;
            }
            return true;
        }

        if (!Ok(content.Summary)) return new Result(null, checkedNumbers, 0);

        var highlights = content.Highlights.Where(h => Ok(h.Title) && Ok(h.Detail)).ToList();
        var spending = content.Spending.Where(s => Ok(s.Comment)).ToList();
        var suggestions = content.Suggestions.Where(Ok).ToList();
        var dropped = content.Highlights.Count - highlights.Count + content.Spending.Count - spending.Count + content.Suggestions.Count - suggestions.Count;

        return new Result(new AiReportContent(content.Summary, highlights, spending, suggestions), checkedNumbers, dropped);
    }

    // 글에서 찾은 숫자 하나: 값, 허용 오차, 비율인지. Valid가 false면 읽을 수 없는 숫자(너무 큼 등) → 확인 못 한 것으로 본다
    internal record Number(decimal Value, decimal Tolerance, bool IsPercent, bool Valid = true);

    private static readonly Number Unreadable = new(0, 0, false, Valid: false);

    internal static IEnumerable<Number> Extract(string text)
    {
        foreach (Match match in AmountPattern.Matches(text))
        {
            var expr = match.Groups["expr"].Value;
            if (!expr.Any(char.IsAsciiDigit)) continue; // "원"만 있음 (예: "회원", "만 원 단위")
            yield return ReadAmount(expr);
        }

        foreach (Match match in PercentPattern.Matches(text))
        {
            var decimals = match.Groups["frac"].Value.Length;
            yield return TryParse(match.Groups["num"].Value, out var value)
                ? new Number(value, decimals > 0 ? 0.1m : 0.5m, true)
                : Unreadable;
        }
    }

    private static Number ReadAmount(string expr)
    {
        // checked: 계산이 decimal 범위를 넘으면 조용히 틀린 값이 되지 않고 OverflowException이 난다 → 읽을 수 없는 숫자로 본다
        try
        {
            decimal value = 0;
            decimal tolerance = 1;
            foreach (Match part in AmountPartPattern.Matches(expr))
            {
                var numberText = part.Groups["num"].Value;
                if (!TryParse(numberText, out var number)) return Unreadable;
                var unitText = part.Groups["unit"].Value;
                var unit = unitText switch
                {
                    "억" => 100_000_000m,
                    "천만" => 10_000_000m,
                    "만" => 10_000m,
                    "천" => 1_000m,
                    _ => 1m,
                };
                value = checked(value + number * unit);
                var decimals = part.Groups["frac"].Value.Length;
                if (unitText.Length > 0)
                {
                    // 마지막(가장 작은) 덩어리가 정밀도를 정한다: 14.2만 → 0.1 × 10,000 = 1,000원 단위 → ±500원
                    tolerance = Math.Max(unit / Pow10(decimals) / 2, 1m);
                }
                else
                {
                    // 원으로 다 쓴 금액: 끝의 0 개수 k → 10^k 단위로 반올림했다고 보고 그 절반 (120,000 → ±5,000, 최대 ±5,000)
                    var digits = numberText.Replace(",", "").Split('.')[0];
                    var zeros = digits.Length - digits.TrimEnd('0').Length;
                    tolerance = Math.Clamp(Pow10(Math.Min(zeros, 10)) / 2, 1m, MaxWonTolerance);
                }
            }
            return new Number(value, tolerance, false);
        }
        catch (OverflowException)
        {
            return Unreadable;
        }
    }

    // 쉼표를 빼고 읽는다. 너무 길어 decimal에 안 들어가면 false (예외를 내지 않는다)
    private static bool TryParse(string number, out decimal value) =>
        decimal.TryParse(number.Replace(",", ""), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);

    private static decimal Pow10(int n)
    {
        var result = 1m;
        for (var i = 0; i < n; i++) result *= 10;
        return result;
    }

    // 입력으로 나올 수 있는 값 목록 (위 설명 2). 정렬해 두고 이진 탐색으로 "값 ± 오차 안에 있는지"를 빨리 찾는다
    private sealed class AllowedValues
    {
        private readonly decimal[] _amounts;
        private readonly decimal[] _percents;

        public AllowedValues(AiInput input)
        {
            // 음수(저금 후 남은 돈이 마이너스 등)는 글에서 "…원 부족"처럼 양수로 쓰므로 모두 절댓값으로 본다
            var amounts = new HashSet<decimal> { 0 };
            var percents = new HashSet<decimal> { 0 };
            void Amount(decimal v) => amounts.Add(Math.Abs(v));
            void Percent(decimal v) => percents.Add(Math.Abs(v));

            // 변화율: b에서 a로 얼마나 바뀌었나 (두 방향 모두 — "늘었다"·"줄었다"를 어느 쪽 기준으로 말해도 되게)
            void ChangeRate(decimal a, decimal b)
            {
                if (b != 0) Percent((a - b) / b * 100);
                if (a != 0) Percent((b - a) / a * 100);
            }
            // 비중: whole에 대한 part의 비율
            void Share(decimal part, decimal whole)
            {
                if (whole != 0) Percent(part / whole * 100);
            }
            // 같은 항목 값들(달마다·시점마다): 값 자체, 서로의 차이, 변화율
            void SameMetric(IReadOnlyList<decimal> values)
            {
                foreach (var v in values) Amount(v);
                for (var i = 0; i < values.Count; i++)
                    for (var j = i + 1; j < values.Count; j++)
                    {
                        Amount(values[i] - values[j]);
                        ChangeRate(values[i], values[j]);
                    }
            }

            // ---- 달별 항목 (수입·지출·저금·남은 돈) ----
            var months = input.Months;
            var withData = months.Where(m => m.TransactionCount > 0).ToList();
            var target = months.Count > 0 ? months[^1] : null;
            foreach (var metric in new Func<AiMonthInput, decimal>[] { m => m.Income, m => m.Expense, m => m.NetSaved, m => m.RemainingAfterSaving })
            {
                SameMetric(months.Select(metric).ToList());
                // 평균 (6개월 전체, 기록이 있는 달만). 평균과 대상 달의 차이·변화율도 ("평균보다 20% 많아요")
                foreach (var group in new[] { months, withData })
                {
                    if (group.Count == 0) continue;
                    var average = group.Average(metric);
                    Amount(average);
                    if (target is not null)
                    {
                        Amount(metric(target) - average);
                        ChangeRate(metric(target), average);
                    }
                }
            }
            foreach (var m in months)
            {
                // 한 달 안: 수입 − 지출, 수입 − 지출 − 저금
                Amount(m.Income - m.Expense);
                Amount(m.Income - m.Expense - m.NetSaved);
                // 그달 수입·지출에 대한 비중 (지출이 수입의 104%, 저금이 수입의 10%)
                foreach (var part in new[] { m.Income, m.Expense, m.NetSaved, m.RemainingAfterSaving, m.Income - m.Expense })
                {
                    Share(part, m.Income);
                    Share(part, m.Expense);
                }
                if (m.SavingRate is { } rate) Percent(rate);
            }
            // 저축률끼리의 차이 (%p)
            var rates = months.Where(m => m.SavingRate is not null).Select(m => m.SavingRate!.Value).ToList();
            for (var i = 0; i < rates.Count; i++)
                for (var j = i + 1; j < rates.Count; j++)
                    Percent(rates[i] - rates[j]);

            // ---- 카테고리 (이번 달·지난달) ----
            var previousMonth = months.Count > 1 ? months[^2] : null;
            foreach (var c in input.Categories.TargetMonth)
            {
                Amount(c.Amount);
                Percent(c.Ratio);
                if (target is not null) { Share(c.Amount, target.Expense); Share(c.Amount, target.Income); }
            }
            foreach (var c in input.Categories.PreviousMonth)
            {
                Amount(c.Amount);
                Percent(c.Ratio);
                if (previousMonth is not null) { Share(c.Amount, previousMonth.Expense); Share(c.Amount, previousMonth.Income); }
            }
            foreach (var now in input.Categories.TargetMonth)
            {
                var before = input.Categories.PreviousMonth.FirstOrDefault(p => p.Category == now.Category);
                if (before is null) continue;
                Amount(now.Amount - before.Amount);
                Amount(now.Amount + before.Amount);
                ChangeRate(now.Amount, before.Amount);
                Percent(now.Ratio - before.Ratio);
            }

            // ---- 요일별 평균 (값 그대로) ----
            foreach (var w in input.WeekdayAverages) Amount(w.Average);

            // ---- 자산 (직전 달 말·대상 달 말) ----
            var assets = input.Assets;
            foreach (var field in new Func<AiAssetPointInput, decimal>[] { a => a.AccountTotal, a => a.SavingTotal, a => a.StockCostBasis, a => a.Total })
                SameMetric(assets.Select(field).ToList());
            foreach (var a in assets)
                foreach (var part in new[] { a.AccountTotal, a.SavingTotal, a.StockCostBasis })
                    Share(part, a.Total);

            if (input.Investment.ReturnRate is { } returnRate) Percent(returnRate);

            _amounts = [.. amounts.Order()];
            _percents = [.. percents.Order()];
        }

        public bool Contains(Number number) =>
            number.Valid
            && InRange(number.IsPercent ? _percents : _amounts, number.Value - number.Tolerance, number.Value + number.Tolerance);

        // 정렬된 배열에서 low 이상인 첫 값을 찾아(이진 탐색) 그 값이 high 이하인지 본다
        private static bool InRange(decimal[] sorted, decimal low, decimal high)
        {
            int lo = 0, hi = sorted.Length;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (sorted[mid] < low) lo = mid + 1;
                else hi = mid;
            }
            return lo < sorted.Length && sorted[lo] <= high;
        }
    }
}
