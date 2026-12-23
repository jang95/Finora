namespace Finora.Api.Services;

// 주택청약 금리 (결정 D33). 은행 상품설명서(2026-11 기준, 국토교통부 고시 변동금리)의 가입기간 구간 금리.
//
// 이자 계산 (설명서 원문): 단리. 입금 건마다 "입금액 × 약정이율 × 일수(입금일 ~ 해지 전날) ÷ 365"를 더해 해지할 때 한꺼번에 준다.
// 약정이율은 해지할 때의 가입기간 구간 금리이고, 모든 입금 건에 같은 금리를 쓴다 (오래 들수록 처음 넣은 돈에도 높은 금리).
//
//   가입기간        주택청약종합저축   청년 주택드림
//   1개월 이내         0%              0%
//   1년 미만          2.3%            3.7%
//   2년 미만          2.8%            4.2%
//   2년 ~ 10년        3.1%            4.5%
//   10년 초과         3.1%            3.1%
//
// 청년 주택드림 우대금리는 가입 2년 이상일 때만 준다 (당첨 해지 예외). 그래서 "오늘 해지하면" 계산에서
// 2년 미만이면 일반 금리를 쓴다. 기존 통장에서 전환해 온 돈(Finora의 기존 금액 Opening)도 일반 금리다.
// 근사: 정부가 금리를 바꾸면 변경일 이후 구간만 새 금리를 붙이지만, Finora는 지금 금리 하나로 계산한다. 원금 5천만 원 한도도 반영하지 않는다
public static class HousingRates
{
    // 가입일 start에 가입해 today에 해지할 때의 연 금리(%)
    public static decimal Rate(DateOnly start, DateOnly today, bool youth)
    {
        // "1개월 이내 무이자": 가입일 + 1달이 지나야 이자가 붙는다
        if (today <= start.AddMonths(1)) return 0m;
        var years = SavingCalculator.FullMonths(start, today) / 12;
        // "2년 이상 ~ 10년 이내": 정확히 10년 되는 날까지 포함한다 (years < 10으로 쓰면 그날이 빠진다)
        // 근사: 10년을 넘기면 앞 10년분도 3.1%로 계산한다 (실제로는 넘은 기간만 3.1%일 수 있다)
        if (youth && years >= 2 && today <= start.AddYears(10)) return 4.5m;
        return years switch
        {
            0 => 2.3m,
            1 => 2.8m,
            _ => 3.1m,
        };
    }
}
