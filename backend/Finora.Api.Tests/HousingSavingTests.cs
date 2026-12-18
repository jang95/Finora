using Finora.Api.Data.Entities;
using Finora.Api.Services;

namespace Finora.Api.Tests;

// 주택청약 금리·"오늘 해지하면" 계산 (결정 D33). 서버·DB 없이 HousingRates·SavingCalculator만 확인한다.
// 기대값은 손으로 계산한 값이다 (SavingCalculatorTests 설명 참고). 금액은 모두 가짜 데이터
public class HousingSavingTests
{
    private static readonly DateOnly Start = new(2024, 1, 10);

    [Theory]
    // 1개월 이내 무이자 (가입일 + 1달까지)
    [InlineData("2024-02-10", false, 0)]
    [InlineData("2024-02-11", false, 2.3)]
    [InlineData("2025-01-09", false, 2.3)]
    [InlineData("2025-01-10", false, 2.8)]
    [InlineData("2026-01-10", false, 3.1)]
    // 청년 주택드림: 2년이 지나야 우대금리 4.5%, 그 전에 해지하면 일반 금리. 10년이 넘으면 3.1%
    [InlineData("2025-06-01", true, 2.8)]
    [InlineData("2026-01-10", true, 4.5)]
    [InlineData("2033-12-31", true, 4.5)]
    [InlineData("2034-01-10", true, 4.5)] // 정확히 10년 되는 날까지 청년 금리
    [InlineData("2034-01-11", true, 3.1)]
    public void Rate_DependsOnMembershipLength(string today, bool youth, decimal expected)
    {
        Assert.Equal(expected, HousingRates.Rate(Start, DateOnly.Parse(today), youth));
    }

    [Fact]
    public void Calculate_YouthHousing_OpeningUsesGeneralRate()
    {
        // 2024-01-10 가입, 2026-01-10에 해지한다고 보면 가입 2년 → 일반 3.1%, 청년 4.5%
        // - 기존 금액(전환원금) 100만 원: 731일(2024년은 윤년) × 3.1% → 1,000,000 × 0.031 × 731 / 365 = 62,084.93…
        // - 2025-01-10 입금 10만 원: 365일 × 4.5% → 4,500
        // 이자 66,584 (원 미만 버림) / 세금 15.4% = 10,253 / 수령 1,100,000 + 66,584 − 10,253 = 1,156,331
        var saving = NewHousing(youth: true);
        var entries = new[]
        {
            Entry(SavingEntryType.Opening, Start, 1_000_000m),
            Entry(SavingEntryType.Deposit, new DateOnly(2025, 1, 10), 100_000m),
        };

        var result = SavingCalculator.Calculate(saving, entries, today: new DateOnly(2026, 1, 10));

        Assert.Equal(1_100_000m, result.ExpectedPrincipal);
        Assert.Equal(66_584m, result.ExpectedInterest);
        Assert.Equal(10_253m, result.ExpectedTax);
        Assert.Equal(1_156_331m, result.ExpectedReceive);
        Assert.Equal(4.5m, result.HousingRate);
        // 만기가 없어서 기간 진행률·계획 대비가 없다 (기존 금액이 커도 이상한 진행률이 나오지 않는다)
        Assert.Null(result.TimeProgress);
        Assert.Null(result.PlannedToDate);
        Assert.Null(result.PlanDifference);
        // 목표 금액이 없으면 금액 진행률도 없다
        Assert.Null(result.AmountProgress);
    }

    [Fact]
    public void Calculate_GeneralHousing_TargetAmountProgress()
    {
        // 일반 청약: 입금도 3.1% → 3,100. 이자 62,084 + 3,100 = 65,184
        // 목표 금액 300만 원(예: 민영주택 85㎡ 예치기준) → 110만 원 / 300만 원 = 36.7%
        var saving = NewHousing(youth: false);
        saving.TargetAmount = 3_000_000m;
        var entries = new[]
        {
            Entry(SavingEntryType.Opening, Start, 1_000_000m),
            Entry(SavingEntryType.Deposit, new DateOnly(2025, 1, 10), 100_000m),
        };

        var result = SavingCalculator.Calculate(saving, entries, today: new DateOnly(2026, 1, 10));

        Assert.Equal(65_184m, result.ExpectedInterest);
        Assert.Equal(3.1m, result.HousingRate);
        Assert.Equal(36.7m, result.AmountProgress);
    }

    [Fact]
    public void Calculate_YouthUnderTwoYears_UsesGeneralRate_FutureDepositEarnsNothing()
    {
        // 청년 통장이라도 가입 1년(2년 미만)에 해지하면 일반 금리 2.8%
        // - 기존 금액 100만 원: 366일(2024년 윤년) × 2.8% → 28,076.71…
        // - 2024-07-10 입금 10만 원: 184일 × 2.8% → 1,411.50…
        // - 오늘 이후 날짜(2025-02-01) 입금 5만 원: 아직 일수가 없어 이자 0, 원금에는 들어간다
        // 이자 29,488 / 세금 floor(29,488 × 0.154 = 4,541.15) = 4,541
        var saving = NewHousing(youth: true);
        var entries = new[]
        {
            Entry(SavingEntryType.Opening, Start, 1_000_000m),
            Entry(SavingEntryType.Deposit, new DateOnly(2024, 7, 10), 100_000m),
            Entry(SavingEntryType.Deposit, new DateOnly(2025, 2, 1), 50_000m),
        };

        var result = SavingCalculator.Calculate(saving, entries, today: new DateOnly(2025, 1, 10));

        Assert.Equal(2.8m, result.HousingRate);
        Assert.Equal(1_150_000m, result.PaidPrincipal);
        Assert.Equal(29_488m, result.ExpectedInterest);
        Assert.Equal(4_541m, result.ExpectedTax);
    }

    [Fact]
    public void Calculate_WithinFirstMonth_NoInterest()
    {
        var saving = NewHousing(youth: false);
        var entries = new[] { Entry(SavingEntryType.Opening, Start, 1_000_000m) };

        var result = SavingCalculator.Calculate(saving, entries, today: new DateOnly(2024, 2, 10));

        Assert.Equal(0m, result.HousingRate);
        Assert.Equal(0m, result.ExpectedInterest);
        Assert.Equal(1_000_000m, result.ExpectedReceive);
    }

    [Fact]
    public void Calculate_ClosedHousing_NoExpectedValues()
    {
        // 해지해서 완료된 청약은 "오늘 해지하면" 값을 보여주지 않는다 (해지 뒤에도 이자가 늘어나는 것처럼 보이지 않게)
        var saving = NewHousing(youth: false);
        saving.Status = SavingStatus.Completed;
        var entries = new[] { Entry(SavingEntryType.Opening, Start, 1_000_000m) };

        var result = SavingCalculator.Calculate(saving, entries, today: new DateOnly(2026, 1, 10));

        Assert.Null(result.ExpectedInterest);
        Assert.Null(result.ExpectedReceive);
        Assert.Null(result.HousingRate);
    }

    private static Saving NewHousing(bool youth) => new()
    {
        UserId = "test", Name = "테스트 청약", Kind = SavingKind.Housing, StartDate = Start,
        InterestMethod = InterestMethod.Simple, TaxRate = 15.4m, PlannedAmount = 100_000m, IsYouthHousing = youth,
    };

    private static SavingEntry Entry(SavingEntryType type, DateOnly date, decimal amount) =>
        new() { UserId = "test", Type = type, Date = date, Amount = amount };
}
