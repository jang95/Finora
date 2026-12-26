using System.Collections.Concurrent;
using System.Globalization;

namespace Finora.Api.Services;

// 한국 은행 영업일 계산 (결정 D41). 자동이체는 주말·공휴일이면 다음 영업일에 빠져나간다.
// 외부 API 없이 계산한다: 양력 공휴일은 고정, 설날·추석·부처님오신날은 .NET에 들어 있는 한국 음력 달력으로 구하고,
// 대체공휴일은 "관공서의 공휴일에 관한 규정"의 규칙으로 구한다 (노동절·제헌절은 2026년부터 공휴일).
// 미리 계산할 수 없는 날(선거일·임시공휴일)만 아래 Extra 목록에 직접 추가한다.
public static class KoreanHolidays
{
    private static readonly DateOnly[] Extra =
    [
        new(2028, 4, 12), // 제23대 국회의원 선거
    ];

    // KoreanLunisolarCalendar: 음력 날짜 ↔ 양력 날짜를 바꿔 주는 .NET 기본 클래스 (2050년까지 지원)
    private static readonly KoreanLunisolarCalendar Lunar = new();
    private const int LastLunarYear = 2050;

    // 한 해의 공휴일은 바뀌지 않으므로 한 번만 계산해 보관한다.
    // ConcurrentDictionary: 여러 요청이 동시에 읽고 써도 안전한 Dictionary (static이라 모든 요청이 함께 쓴다)
    private static readonly ConcurrentDictionary<int, HashSet<DateOnly>> Cache = new();

    public static bool IsBusinessDay(DateOnly date) =>
        !IsWeekend(date) && !Cache.GetOrAdd(date.Year, HolidaysOf).Contains(date);

    // 그날이 영업일이면 그대로, 아니면 그 뒤의 첫 영업일
    public static DateOnly NextBusinessDay(DateOnly date)
    {
        while (!IsBusinessDay(date)) date = date.AddDays(1);
        return date;
    }

    private static bool IsWeekend(DateOnly date) => date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    // SaturdayCounts: 토요일과 겹쳐도 대체공휴일이 생기는지. 설·추석 연휴는 일요일과 겹칠 때만 생긴다
    // HasSubstitute: 대체공휴일 대상인지 (신정·현충일은 대상이 아니다)
    private record Holiday(DateOnly Date, bool HasSubstitute, bool SaturdayCounts);

    private static HashSet<DateOnly> HolidaysOf(int year)
    {
        var holidays = new List<Holiday>
        {
            new(new(year, 1, 1), false, false), // 신정
            new(new(year, 3, 1), true, true), // 삼일절
            new(new(year, 5, 1), true, true), // 노동절
            new(new(year, 5, 5), true, true), // 어린이날
            new(new(year, 6, 6), false, false), // 현충일
            new(new(year, 7, 17), true, true), // 제헌절
            new(new(year, 8, 15), true, true), // 광복절
            new(new(year, 10, 3), true, true), // 개천절
            new(new(year, 10, 9), true, true), // 한글날
            new(new(year, 12, 25), true, true), // 성탄절
        };
        if (year <= LastLunarYear)
        {
            holidays.Add(new(FromLunar(year, 4, 8), true, true)); // 부처님오신날
            // 설날(음력 1월 1일)과 추석(음력 8월 15일)은 앞뒤 하루씩 연휴
            foreach (var center in new[] { FromLunar(year, 1, 1), FromLunar(year, 8, 15) })
                for (var offset = -1; offset <= 1; offset++)
                    holidays.Add(new(center.AddDays(offset), true, false));
        }

        var dates = holidays.Select(h => h.Date).Concat(Extra.Where(d => d.Year == year)).ToHashSet();

        // 대체공휴일: 일요일(또는 토요일)이나 다른 공휴일과 겹친 날마다, 그 뒤의 첫 평일(공휴일이 아닌 날) 하루
        foreach (var group in holidays.GroupBy(h => h.Date).OrderBy(g => g.Key))
        {
            var isLost = group.Count() > 1
                || group.Key.DayOfWeek == DayOfWeek.Sunday
                || (group.Key.DayOfWeek == DayOfWeek.Saturday && group.Any(h => h.SaturdayCounts));
            if (!isLost || !group.Any(h => h.HasSubstitute)) continue;

            var substitute = group.Key.AddDays(1);
            while (IsWeekend(substitute) || dates.Contains(substitute)) substitute = substitute.AddDays(1);
            dates.Add(substitute);
        }
        return dates;
    }

    // 음력 → 양력. 윤달이 있는 해는 윤달 뒤의 달 번호가 하나씩 밀린다
    // (GetLeapMonth가 7이면 "7번째 달 = 윤6월"이라, 음력 7월은 8번째 달이 된다)
    private static DateOnly FromLunar(int year, int month, int day)
    {
        var leap = Lunar.GetLeapMonth(year);
        var index = leap > 0 && month >= leap ? month + 1 : month;
        return DateOnly.FromDateTime(Lunar.ToDateTime(year, index, day, 0, 0, 0, 0));
    }
}
