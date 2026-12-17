using Finora.Api.Data.Entities;
using Finora.Api.Services;

namespace Finora.Api.Tests;

// 과세 유형 → 세율 (결정 D32). 서버·DB 없이 SavingTaxRules만 확인한다.
public class SavingTaxRulesTests
{
    // 가입일·소득 구분별 세율 표 (Theory 설명은 KoreaTimeTests 참고)
    [Theory]
    // 2025년까지 가입: 소득과 상관없이 1.4%
    [InlineData("2025-12-31", false, 1.4)]
    [InlineData("2025-12-31", true, 1.4)]
    // 총급여 7천만 원 초과: 2026년 가입 5%(6.4%), 2027년 이후 9%(10.4%)
    [InlineData("2026-01-01", true, 6.4)]
    [InlineData("2026-12-31", true, 6.4)]
    [InlineData("2027-01-01", true, 10.4)]
    // 7천만 원 이하·농어민: 2028년 가입분까지 1.4%, 2029년 5%, 2030년 이후 9%
    [InlineData("2026-06-01", false, 1.4)]
    [InlineData("2028-12-31", false, 1.4)]
    [InlineData("2029-01-01", false, 6.4)]
    [InlineData("2030-01-01", false, 10.4)]
    public void MutualLowRate_DependsOnJoinYearAndIncome(string startDate, bool isHighIncome, decimal expected)
    {
        // 속성([InlineData])에는 decimal 값을 쓸 수 없어서 1.4처럼 double로 적는다. xUnit이 decimal 매개변수로 바꿔서 넘겨 준다
        var rate = SavingTaxRules.Rate(SavingTaxType.MutualLowRate, DateOnly.Parse(startDate), isHighIncome);

        Assert.Equal(expected, rate);
    }

    [Theory]
    [InlineData(SavingTaxType.General, 15.4)]
    [InlineData(SavingTaxType.Preferential, 9.5)]
    [InlineData(SavingTaxType.TaxFree, 0)]
    public void OtherTypes_HaveFixedRate(SavingTaxType type, decimal expected)
    {
        // 상호금융이 아니면 가입일·소득 구분과 상관없다
        Assert.Equal(expected, SavingTaxRules.Rate(type, new DateOnly(2027, 5, 1), isHighIncome: true));
    }
}
