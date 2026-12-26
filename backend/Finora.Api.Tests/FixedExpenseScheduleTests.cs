using System.Globalization;
using Finora.Api.Services;

namespace Finora.Api.Tests;

// 고정 지출 결제 날짜 계산 (결정 D40)
public class FixedExpenseScheduleTests
{
    // [Theory] + [InlineData]: 같은 테스트를 값만 바꿔 여러 번 실행한다
    [Theory]
    [InlineData("2026-12-10", 25, null, "2026-12-25")] // 이번 달 결제일이 아직 안 지남
    [InlineData("2026-12-10", 10, null, "2026-12-10")] // 오늘이 결제일
    [InlineData("2026-12-10", 5, null, "2027-01-05")] // 이미 지남 → 다음 달 (해가 바뀜)
    [InlineData("2027-02-10", 31, null, "2027-02-28")] // 없는 날 → 말일
    [InlineData("2028-02-10", 31, null, "2028-02-29")] // 윤년
    [InlineData("2027-04-30", 31, null, "2027-04-30")] // 말일 당일
    [InlineData("2027-01-31", 30, null, "2027-02-28")] // 다음 달에서도 말일로 맞춘다
    [InlineData("2026-12-10", 20, "2026-12-05", "2027-01-20")] // 이번 달은 이미 적음 → 또 적지 않는다
    [InlineData("2026-12-10", 20, "2026-11-05", "2026-12-20")] // 지난달에 적은 것은 상관없다
    public void Next(string today, int paymentDay, string? lastRecorded, string expected) =>
        Assert.Equal(Date(expected), FixedExpenseSchedule.Next(Date(today), paymentDay, moveToBusinessDay: false, lastRecorded is null ? null : Date(lastRecorded)));

    // 휴일이면 다음 영업일. 결제일(미루기 전)과 기록일(미룬 뒤)을 함께 확인한다
    [Theory]
    [InlineData("2026-12-10", 26, null, "2026-12-26", "2026-12-28")] // 토요일 → 월요일
    [InlineData("2026-12-27", 26, null, "2026-12-26", "2026-12-28")] // 결제일은 지났지만 아직 적기 전(일요일)이면 이번 달 것
    [InlineData("2026-12-29", 26, null, "2027-01-26", "2027-01-26")]
    [InlineData("2027-02-01", 31, null, "2027-01-31", "2027-02-01")] // 지난달 말일 결제가 이번 달로 밀림
    [InlineData("2027-02-01", 31, "2027-01-31", "2027-02-28", "2027-03-02")] // 1월분을 2월에 적었어도 2월분은 따로 있다
    public void Next_MovesToBusinessDay(string today, int paymentDay, string? lastRecorded, string payment, string record)
    {
        var next = FixedExpenseSchedule.Next(Date(today), paymentDay, moveToBusinessDay: true, lastRecorded is null ? null : Date(lastRecorded));
        Assert.Equal(Date(payment), next);
        Assert.Equal(Date(record), FixedExpenseSchedule.RecordDate(next, moveToBusinessDay: true));
    }

    private static DateOnly Date(string value) => DateOnly.Parse(value, CultureInfo.InvariantCulture);
}
