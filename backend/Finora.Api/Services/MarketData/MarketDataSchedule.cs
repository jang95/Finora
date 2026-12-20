namespace Finora.Api.Services.MarketData;

// "지금 갱신할 때인가" 계산 (결정 D37). 시각은 모두 한국 시간(KoreaTime.Now)으로 받는다.
// 공휴일 달력은 없다: 공휴일에는 "새 값이 있어야 할 것 같아서" 확인하지만, 받아 보면 날짜가 같아 저장하지 않고 다음 시간에 다시 확인한다
public static class MarketDataSchedule
{
    // 주식 시세는 다음 영업일 13시 이후에 올라온다 → 여유를 두고 14시부터 받는다
    public static readonly TimeSpan StockPublishTime = new(14, 0, 0);

    // 수출입은행 환율은 영업일 11시쯤 고시된다 → 11시 30분부터 받는다
    public static readonly TimeSpan RatePublishTime = new(11, 30, 0);

    // 주식: 저장된 최신 기준일이 "지금 받을 수 있어야 할 최신 기준일"보다 오래됐으면 갱신
    public static bool StocksDue(DateTime nowKst, DateOnly? latestStored) =>
        latestStored is null || latestStored < ExpectedLatestPriceDate(nowKst);

    // 환율: 저장된 최신 날짜가 "지금 고시됐어야 할 날"보다 오래됐으면 갱신 (평일 11:30 전이면 그 전 평일 값까지만 기대)
    public static bool RatesDue(DateTime nowKst, DateOnly? latestStored) =>
        latestStored is null || latestStored < ExpectedLatestRateDate(nowKst);

    // 예: 화요일 14시 이후 → 월요일 값. 화요일 오전 → 금요일 값. 토·일 → 목요일 값 (금요일 값은 월요일 13시에 나온다)
    public static DateOnly ExpectedLatestPriceDate(DateTime nowKst)
    {
        var today = DateOnly.FromDateTime(nowKst);
        // 값이 올라오는 날: 오늘이 평일이고 14시가 지났으면 오늘, 아니면 그 전 평일
        var publishDay = IsWeekday(today) && nowKst.TimeOfDay >= StockPublishTime ? today : PreviousWeekday(today);
        return PreviousWeekday(publishDay);
    }

    public static DateOnly ExpectedLatestRateDate(DateTime nowKst)
    {
        var today = DateOnly.FromDateTime(nowKst);
        return IsWeekday(today) && nowKst.TimeOfDay >= RatePublishTime ? today : PreviousWeekday(today);
    }

    private static bool IsWeekday(DateOnly date) => date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    // date 바로 전의 평일 (월요일이면 금요일)
    private static DateOnly PreviousWeekday(DateOnly date)
    {
        var previous = date.AddDays(-1);
        while (!IsWeekday(previous)) previous = previous.AddDays(-1);
        return previous;
    }
}
