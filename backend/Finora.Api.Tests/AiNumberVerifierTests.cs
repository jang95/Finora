using Finora.Api.DTOs;
using Finora.Api.Services.Ai;

namespace Finora.Api.Tests;

// AI 답의 숫자 대조 (결정 D39). 실제 같은 한국어 문장으로, 맞는 숫자는 통과하고 지어낸 숫자는 걸러지는지 확인한다
public class AiNumberVerifierTests
{
    // 가짜 집계 (6개월, 수입은 매달 3,000,000, 저금 300,000, 저축률 10%):
    //   지출 85만·100만·95만·105만·88만(10월)·115만(11월) → 6개월 평균 98만
    //   쇼핑 11월 720,000 / 10월 310,000 (+132.3%), 식비 300,000 / 280,000
    //   자산: 계좌 4,600,000 → 5,400,000, 저금 1,000,000 → 1,300,000, 합계 5,600,000 → 6,700,000 (+1,100,000)
    private static AiInput Input()
    {
        decimal[] expenses = [850_000m, 1_000_000m, 950_000m, 1_050_000m, 880_000m, 1_150_000m];
        var months = expenses
            .Select((e, i) => new AiMonthInput($"2026-{i + 6:00}", 40, 3_000_000m, e, 10.0m, 300_000m, 3_000_000m - e - 300_000m))
            .ToList();
        return new AiInput(
            "2026-11",
            false,
            "KRW",
            months,
            new AiCategoriesInput(
                [new AiCategoryAmountInput("쇼핑", 720_000m, 62.6m), new AiCategoryAmountInput("식비", 300_000m, 26.1m)],
                [new AiCategoryAmountInput("쇼핑", 310_000m, 35.2m), new AiCategoryAmountInput("식비", 280_000m, 31.8m)]),
            [new AiWeekdayInput(DayOfWeek.Saturday, 210_500m)],
            [
                new AiAssetPointInput("2026-10", new DateOnly(2026, 10, 31), 4_600_000m, 1_000_000m, 0m, 5_600_000m),
                new AiAssetPointInput("2026-11", new DateOnly(2026, 11, 30), 5_400_000m, 1_300_000m, 0m, 6_700_000m),
            ],
            new AiInvestmentInput(12.5m));
    }

    private static AiReportContent Content(string summary) => new(summary, [], [], []);

    [Theory]
    [InlineData("이번 달 지출은 1,150,000원으로 지난달보다 270,000원 늘었어요.")]   // 입력값, 같은 항목의 달 사이 차이
    [InlineData("최근 6개월 평균 약 98만 원보다 많이 썼어요.")]                     // 6개월 평균 지출 (980,000)
    [InlineData("쇼핑이 지난달보다 132% 늘었어요.")]                                // (720,000 − 310,000) / 310,000
    [InlineData("쇼핑이 지난달보다 41만 원 늘었어요.")]                             // 같은 카테고리 두 달 차이
    [InlineData("식비로 30만 원을 썼어요.")]                                        // 만 원 반올림
    [InlineData("지출이 지난달보다 30.7% 늘었어요.")]                               // (1,150,000 − 880,000) / 880,000
    [InlineData("지출이 수입의 38.3%예요.")]                                       // 그달 수입에 대한 비중
    [InlineData("저축률은 10.0%로 지난달과 같아요.")]
    [InlineData("저금 후 1,550,000원이 남았어요.")]
    [InlineData("자산이 지난달보다 110만 원 늘었어요.")]                            // 자산 합계 두 시점 차이
    [InlineData("투자 수익률은 12.5%예요.")]
    [InlineData("토요일 하루 평균 21만 원을 썼어요.")]                               // 210,500 ≈ 21만 (± 5,000)
    [InlineData("2026년 11월, 6개월 중 3번째로 많아요.")]                           // 원·% 아닌 숫자는 보지 않는다
    public void Accepts_NumbersFromInput(string summary)
    {
        var result = AiNumberVerifier.Verify(Content(summary), Input());
        Assert.NotNull(result.Content);
    }

    [Theory]
    [InlineData("이번 달 저축이 500만 원 늘었어요.")]       // Qwen이 지어낸 종류의 숫자
    [InlineData("지출이 37% 늘었어요.")]                    // 아무 관계없는 비율
    [InlineData("지출은 1,145,000원이었어요.")]             // 원으로 쓴 금액: 끝의 0이 3개 → ± 500원만
    [InlineData("식비로 90만 원을 썼어요.")]
    [InlineData("식비 비중이 45%예요.")]
    [InlineData("지출은 99999999999999999999999999999999원이에요.")] // decimal에 안 들어가는 숫자 → 예외 없이 확인 못 함
    public void Rejects_InventedSummaryNumber(string summary)
    {
        var result = AiNumberVerifier.Verify(Content(summary), Input());
        Assert.Null(result.Content);
    }

    [Fact]
    public void DropsOnlyItemsWithInventedNumbers()
    {
        var content = new AiReportContent(
            "이번 달 지출은 115만 원이에요.",
            [new AiHighlight("쇼핑 증가", "쇼핑이 지난달보다 41만 원 늘었어요."), new AiHighlight("지어냄", "보너스 500만 원이 들어왔어요.")],
            [new AiSpendingComment("식비", "지난달보다 20,000원 늘었어요. 외식을 줄여 보세요."), new AiSpendingComment("교통", "교통비가 1,234원이에요.")],
            ["식비를 28만 원 수준으로 돌려 보세요.", "매달 1,234,567원씩 더 저축해 보세요."]);

        var result = AiNumberVerifier.Verify(content, Input());

        Assert.NotNull(result.Content);
        Assert.Equal("쇼핑 증가", Assert.Single(result.Content.Highlights).Title);
        Assert.Equal("식비", Assert.Single(result.Content.Spending).Category);
        Assert.Equal("식비를 28만 원 수준으로 돌려 보세요.", Assert.Single(result.Content.Suggestions));
        Assert.Equal(3, result.DroppedItems);
    }

    [Theory]
    [InlineData("98만 원", 980_000, 5_000)]
    [InlineData("14.2만원", 142_000, 500)]
    [InlineData("1억 2,000만 원", 120_000_000, 5_000)]
    [InlineData("5천 원", 5_000, 500)]
    [InlineData("3,120,000원", 3_120_000, 5_000)]   // 끝의 0이 4개 → ± 5,000 (최대)
    [InlineData("120,000원", 120_000, 5_000)]
    [InlineData("1,500원", 1_500, 50)]               // 끝의 0이 2개 → ± 50
    [InlineData("1,234원", 1_234, 1)]
    public void Extracts_KoreanAmountForms(string text, int value, int tolerance)
    {
        var number = Assert.Single(AiNumberVerifier.Extract(text));
        Assert.Equal(value, number.Value);
        Assert.Equal(tolerance, number.Tolerance);
        Assert.False(number.IsPercent);
        Assert.True(number.Valid);
    }

    [Fact]
    public void Ignores_WonWithoutDigits()
    {
        Assert.Empty(AiNumberVerifier.Extract("회원님, 만 원 단위로 반올림했어요."));
    }
}
