using System.Globalization;
using Finora.Api.Services;

namespace Finora.Api.Tests;

// 은행 영업일 계산 (결정 D41). 실제 달력(월력요항)의 날짜와 비교한다
public class KoreanHolidaysTests
{
    [Fact]
    public void Year2027_MatchesOfficialCalendar()
    {
        // 평일인 공휴일 전부 (주말과 겹친 날은 어차피 영업일이 아니라 뺐다). * = 대체공휴일
        string[] expected =
        [
            "2027-01-01", "2027-02-08", "2027-02-09", // 신정, 설 연휴, *설날
            "2027-03-01", "2027-05-03", "2027-05-05", "2027-05-13", // 삼일절, *노동절, 어린이날, 부처님오신날
            "2027-07-19", "2027-08-16", // *제헌절, *광복절
            "2027-09-14", "2027-09-15", "2027-09-16", // 추석 연휴
            "2027-10-04", "2027-10-11", "2027-12-27", // *개천절, *한글날, *성탄절
        ];
        Assert.Equal(expected, WeekdayHolidays(2027));
    }

    [Theory]
    [InlineData("2026-02-16")] // 설 연휴 첫날
    [InlineData("2026-03-02")] // 삼일절(일) 대체
    [InlineData("2026-05-25")] // 부처님오신날(일) 대체
    [InlineData("2026-09-25")] // 추석
    [InlineData("2025-05-06")] // 어린이날과 부처님오신날이 겹쳐 하루 대체
    [InlineData("2025-10-08")] // 추석 연휴가 일요일과 겹침. 2025년은 윤6월이 있어 음력 8월 계산도 확인된다
    [InlineData("2028-04-12")] // 국회의원 선거 (Extra 목록)
    [InlineData("2028-10-05")] // 추석과 개천절이 겹침
    public void Holiday_IsNotBusinessDay(string date) => Assert.False(KoreanHolidays.IsBusinessDay(Date(date)));

    [Theory]
    [InlineData("2026-09-28")] // 추석 연휴가 토요일과 겹치면 대체공휴일이 없다
    [InlineData("2026-06-08")] // 현충일(토)은 대체공휴일이 없다
    [InlineData("2025-05-07")]
    [InlineData("2028-10-06")]
    [InlineData("2026-12-31")]
    public void Weekday_IsBusinessDay(string date) => Assert.True(KoreanHolidays.IsBusinessDay(Date(date)));

    // 설 연휴(토~화)를 한 번에 건너뛴다
    [Fact]
    public void NextBusinessDay_SkipsLongHoliday() =>
        Assert.Equal(Date("2027-02-10"), KoreanHolidays.NextBusinessDay(Date("2027-02-06")));

    private static IEnumerable<string> WeekdayHolidays(int year)
    {
        for (var date = new DateOnly(year, 1, 1); date.Year == year; date = date.AddDays(1))
            if (date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !KoreanHolidays.IsBusinessDay(date))
                yield return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static DateOnly Date(string value) => DateOnly.Parse(value, CultureInfo.InvariantCulture);
}
