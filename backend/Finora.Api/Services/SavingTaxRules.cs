using Finora.Api.Data.Entities;

namespace Finora.Api.Services;

// 과세 유형 → 이자 세율(%) 계산 (결정 D32). DB를 쓰지 않는 순수 계산이라 단위 테스트로 확인한다 (SavingTaxRulesTests).
//
// 상호금융 예탁금 저율과세 (조세특례제한법 제89조의3, 2025년 12월 개정 → 2026-01-01 시행). 세율은 **가입일** 기준이다.
//   - 2025년까지 가입: 모두 1.4% (소득세 면제, 농어촌특별세 1.4%만)
//   - 총급여 7천만 원 이하 또는 농어민 조합원: 2028년 가입분까지 1.4%, 2029년 가입분 5%, 2030년 이후 9%
//   - 총급여 7천만 원 초과(IsHighIncome): 2026년 가입분 5%, 2027년 이후 9%
// 5%·9%는 법 세율이다. 실제로 떼이는 세금은 지방소득세(소득세의 10%)와 농어촌특별세(감면받은 세금의 10%)가 더해진 값으로 본다.
//   5% → 5 + 0.5 + (14 − 5) × 0.1 = 6.4%
//   9% → 9 + 0.9 + (14 − 9) × 0.1 = 10.4%
// (실제 통장 내역으로 한 번 확인 필요. 1인당 예탁금 3천만 원 한도는 아직 반영하지 않는다)
public static class SavingTaxRules
{
    public const decimal GeneralRate = 15.4m;
    public const decimal PreferentialRate = 9.5m;
    public const decimal MutualTaxFreeRate = 1.4m;
    public const decimal MutualFivePercentRate = 6.4m;
    public const decimal MutualNinePercentRate = 10.4m;

    // switch 식(expression): 값에 따라 결과 하나를 고른다. TypeScript의 switch문과 달리 값을 바로 돌려주고 break가 없다.
    // _ 는 "나머지 모든 경우" (TypeScript switch의 default와 같은 역할)
    public static decimal Rate(SavingTaxType type, DateOnly startDate, bool isHighIncome) => type switch
    {
        SavingTaxType.MutualLowRate => MutualRate(startDate.Year, isHighIncome),
        SavingTaxType.Preferential => PreferentialRate,
        SavingTaxType.TaxFree => 0m,
        _ => GeneralRate,
    };

    private static decimal MutualRate(int joinYear, bool isHighIncome)
    {
        if (joinYear <= 2025) return MutualTaxFreeRate;
        if (isHighIncome) return joinYear == 2026 ? MutualFivePercentRate : MutualNinePercentRate;
        if (joinYear <= 2028) return MutualTaxFreeRate;
        return joinYear == 2029 ? MutualFivePercentRate : MutualNinePercentRate;
    }
}
