using Finora.Api.Services;
using Finora.Api.Services.MarketData;

namespace Finora.Api.Tests;

// 시세 자동 갱신 시각 (결정 D37). 2026-12-14가 월요일이다. 시각은 한국 시간
public class MarketDataScheduleTests
{
    [Theory]
    // 화요일 오전: 월요일 값은 아직(13시 이후 공개) → 금요일 값까지 기대
    [InlineData("2026-12-15T10:00", "2026-12-11")]
    // 화요일 14시부터 월요일 값
    [InlineData("2026-12-15T14:00", "2026-12-14")]
    // 월요일 오전: 금요일 값은 월요일 13시 이후 → 목요일 값까지
    [InlineData("2026-12-14T09:00", "2026-12-10")]
    // 토·일: 금요일 값은 월요일에 나오므로 목요일 값
    [InlineData("2026-12-19T15:00", "2026-12-17")]
    [InlineData("2026-12-20T23:00", "2026-12-17")]
    public void ExpectedLatestPriceDate(string nowKst, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), MarketDataSchedule.ExpectedLatestPriceDate(DateTime.Parse(nowKst)));

    [Theory]
    [InlineData("2026-12-15T11:29", "2026-12-14")]
    [InlineData("2026-12-15T11:30", "2026-12-15")]
    [InlineData("2026-12-14T08:00", "2026-12-11")]
    [InlineData("2026-12-20T12:00", "2026-12-18")]
    public void ExpectedLatestRateDate(string nowKst, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), MarketDataSchedule.ExpectedLatestRateDate(DateTime.Parse(nowKst)));

    [Fact]
    public void Due_WhenEmptyOrOlderThanExpected()
    {
        var tuesdayAfternoon = new DateTime(2026, 12, 15, 15, 0, 0);
        Assert.True(MarketDataSchedule.StocksDue(tuesdayAfternoon, null));
        Assert.True(MarketDataSchedule.StocksDue(tuesdayAfternoon, new DateOnly(2026, 12, 11)));
        Assert.False(MarketDataSchedule.StocksDue(tuesdayAfternoon, new DateOnly(2026, 12, 14)));
        Assert.True(MarketDataSchedule.RatesDue(tuesdayAfternoon, new DateOnly(2026, 12, 14)));
        Assert.False(MarketDataSchedule.RatesDue(tuesdayAfternoon, new DateOnly(2026, 12, 15)));
    }

    [Fact]
    public void KoreaNow_FromUtcClock()
    {
        // UTC 05:00 = 한국 14:00
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 5, 0, 0, TimeSpan.Zero));
        Assert.Equal(new DateTime(2026, 12, 15, 14, 0, 0), KoreaTime.Now(clock));
    }
}

// 정해진 시각을 "지금"으로 알려주는 가짜 시계 (KoreaTimeTests.TestClock과 같은 방식, 여러 테스트가 같이 쓴다)
public class FixedClock(DateTimeOffset utcNow) : TimeProvider
{
    public DateTimeOffset UtcNow { get; set; } = utcNow;

    public override DateTimeOffset GetUtcNow() => UtcNow;
}
