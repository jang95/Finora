namespace Finora.Api.Services;

// 고정 지출의 결제 날짜 계산 (결정 D40, D41). DB도 시계도 쓰지 않는 순수 계산이라 테스트하기 쉽다.
// 날짜가 두 가지다:
// - 결제일: 매월 정해진 날 (없는 날이면 말일). DB의 NextDate·LastRecordedDate는 이 날짜로 저장한다
// - 기록일: 실제로 가계부에 적는 날. "휴일이면 다음 영업일"을 골랐으면 결제일보다 늦을 수 있다
//   (1월 31일 일요일 결제 → 2월 1일에 기록. 이래도 "1월분을 적었다"는 것을 알아야 2월분을 빠뜨리지 않는다)
public static class FixedExpenseSchedule
{
    // 그 해·달의 결제일. 없는 날이면 말일: 31일 결제 → 4월 30일, 2월 28일(윤년 29일)
    public static DateOnly DateIn(int year, int month, int paymentDay) =>
        new(year, month, Math.Min(paymentDay, DateTime.DaysInMonth(year, month)));

    // 결제일 → 기록일
    public static DateOnly RecordDate(DateOnly paymentDate, bool moveToBusinessDay) =>
        moveToBusinessDay ? KoreanHolidays.NextBusinessDay(paymentDate) : paymentDate;

    // 다음 결제일: 기록일이 오늘이거나 그 뒤인 첫 결제일. 단 이미 적은 달(lastRecorded)은 건너뛴다.
    // 등록할 때 이번 달 결제가 지났으면 다음 달이 된다 → 이미 직접 적은 거래와 겹치지 않는다
    // startMonth: 시작하는 달. 있으면 그 전 달은 보지 않는다 (결정 D42)
    public static DateOnly Next(DateOnly today, int paymentDay, bool moveToBusinessDay, DateOnly? lastRecorded, DateOnly? startMonth = null)
    {
        // 지난달부터 본다: 지난달 말일 결제가 휴일이라 이번 달로 밀려 있을 수 있다. 달만 비교하려고 모두 그달 1일로 바꾼다
        var month = FirstDay(today).AddMonths(-1);
        if (lastRecorded is { } last && FirstDay(last) >= month) month = FirstDay(last).AddMonths(1);
        if (startMonth is { } start && FirstDay(start) > month) month = FirstDay(start);

        while (true)
        {
            var date = DateIn(month.Year, month.Month, paymentDay);
            if (RecordDate(date, moveToBusinessDay) >= today) return date;
            month = month.AddMonths(1);
        }
    }

    // 방금 적은 결제일의 다음 달 결제일
    public static DateOnly Following(DateOnly paymentDate, int paymentDay)
    {
        var month = FirstDay(paymentDate).AddMonths(1);
        return DateIn(month.Year, month.Month, paymentDay);
    }

    public static DateOnly FirstDay(DateOnly date) => new(date.Year, date.Month, 1);
}
