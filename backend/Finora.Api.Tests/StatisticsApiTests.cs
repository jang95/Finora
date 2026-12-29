using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Finora.Api.Tests;

// 기간 요약 API (Phase 6 완료 기준: "통계 숫자가 가계부 데이터와 일치")
public class StatisticsApiTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private readonly WebApplicationFactory<Program> _server =
        factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000"));

    private record CategoryDto(int Id, string Name, string Type);

    private record SummaryDto(string From, string To, decimal Income, decimal Expense, decimal Balance, decimal TotalAssets);

    [Fact]
    public async Task Summary_SumsPeriodAndAccumulatesTotalAssetsUntilTo()
    {
        var (client, food, salary) = await NewUserAsync();
        // 9월 (기간 전): 급여 3,000,000 / 식비 500,000.25 → 누적 총자산에만 들어간다
        await CreateAsync(client, "2026-09-25", "Income", salary, 3000000);
        await CreateAsync(client, "2026-09-30", "Expense", food, 500000.25m);
        // 10월 (기간): 양 끝 날짜 포함
        await CreateAsync(client, "2026-10-01", "Income", salary, 100000);
        await CreateAsync(client, "2026-10-15", "Expense", food, 12000.50m);
        await CreateAsync(client, "2026-10-31", "Expense", food, 8000);
        // 11월 (기간 후): 어디에도 들어가면 안 된다
        await CreateAsync(client, "2026-11-01", "Income", salary, 999999);

        var summary = await SummaryAsync(client, "2026-10-01", "2026-10-31");

        Assert.Equal("2026-10-01", summary.From);
        Assert.Equal("2026-10-31", summary.To);
        Assert.Equal(100000m, summary.Income);
        Assert.Equal(20000.50m, summary.Expense);
        Assert.Equal(79999.50m, summary.Balance);
        // 3,000,000 − 500,000.25 + 100,000 − 12,000.50 − 8,000
        Assert.Equal(2579999.25m, summary.TotalAssets);
    }

    [Fact]
    public async Task Summary_SingleDay_IncludesOnlyThatDay()
    {
        var (client, food, _) = await NewUserAsync();
        await CreateAsync(client, "2026-10-13", "Expense", food, 1000);
        await CreateAsync(client, "2026-10-14", "Expense", food, 2000);
        await CreateAsync(client, "2026-10-15", "Expense", food, 4000);

        var summary = await SummaryAsync(client, "2026-10-14", "2026-10-14");

        Assert.Equal(2000m, summary.Expense);
        Assert.Equal(-3000m, summary.TotalAssets); // 13일 + 14일 지출 (15일은 제외)
    }

    [Fact]
    public async Task Summary_WithNoTransactions_ReturnsZeros()
    {
        var (client, _, _) = await NewUserAsync();

        var summary = await SummaryAsync(client, "2026-10-01", "2026-10-31");

        Assert.Equal(new SummaryDto("2026-10-01", "2026-10-31", 0m, 0m, 0m, 0m), summary);
    }

    [Fact]
    public async Task Summary_FromAfterTo_Returns400OnTo()
    {
        var (client, _, _) = await NewUserAsync();

        var response = await client.GetAsync("/api/statistics/summary?from=2026-10-31&to=2026-10-01");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("errors").TryGetProperty("to", out _), $"errors에 to가 없습니다: {body}");
    }

    [Theory]
    [InlineData("/api/statistics/summary?from=2026-10-01")]
    [InlineData("/api/statistics/summary?from=2026-13-01&to=2026-10-31")]
    [InlineData("/api/statistics/summary?from=1999-12-31&to=2026-10-31")]
    public async Task Summary_WithInvalidQuery_Returns400(string url)
    {
        var (client, _, _) = await NewUserAsync();

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- 카테고리별 지출 ----

    [Fact]
    public async Task Categories_SumsExpensePerCategoryLargestFirstWithRoundedRatio()
    {
        var (client, food, salary) = await NewUserAsync();
        var transport = await CategoryIdAsync(client, "교통");
        await CreateAsync(client, "2026-10-01", "Expense", food, 300);
        await CreateAsync(client, "2026-10-31", "Expense", food, 51);
        await CreateAsync(client, "2026-10-15", "Expense", transport, 49);
        await CreateAsync(client, "2026-10-15", "Income", salary, 999999);    // 수입은 지출 비중에 안 들어간다
        await CreateAsync(client, "2026-11-01", "Expense", transport, 5000);  // 기간 밖

        var expenses = await CategoriesAsync(client, "2026-10-01", "2026-10-31");

        // 식비 351 / 400 = 87.75% → 87.8, 교통 49 / 400 = 12.25% → 12.3
        // (딱 중간(…5)은 올린다. C# 기본 반올림이었다면 12.2가 된다)
        Assert.Equal(
            [new CategoryExpenseDto(food, "식비", 351m, 87.8m, false, false), new CategoryExpenseDto(transport, "교통", 49m, 12.3m, false, false)],
            expenses);
    }

    [Fact]
    public async Task Categories_WithNoExpense_ReturnsEmptyList()
    {
        var (client, _, salary) = await NewUserAsync();
        await CreateAsync(client, "2026-10-15", "Income", salary, 1000);

        Assert.Empty(await CategoriesAsync(client, "2026-10-01", "2026-10-31"));
    }

    // 교통 › 대중교통 › 버스 / 교통 › 택시 계층에서 한 단계씩 펼치기 (결정 D23)
    [Fact]
    public async Task Categories_RollsUpSubcategories_AndDrillsDownOneLevelAtATime()
    {
        var (client, food, _) = await NewUserAsync();
        var transport = await CategoryIdAsync(client, "교통");
        var publicTransit = await CreateCategoryAsync(client, "대중교통", transport);
        var bus = await CreateCategoryAsync(client, "버스", publicTransit);
        var taxi = await CreateCategoryAsync(client, "택시", transport);
        await CreateAsync(client, "2026-10-01", "Expense", bus, 300);
        await CreateAsync(client, "2026-10-02", "Expense", publicTransit, 100); // 대중교통에 직접 (버스·지하철 구분 없이)
        await CreateAsync(client, "2026-10-03", "Expense", taxi, 400);
        await CreateAsync(client, "2026-10-04", "Expense", transport, 200);     // 교통에 직접
        await CreateAsync(client, "2026-10-05", "Expense", food, 1000);

        var roots = await CategoriesAsync(client, "2026-10-01", "2026-10-31");
        var underTransport = await CategoriesAsync(client, "2026-10-01", "2026-10-31", transport);
        var underTransit = await CategoriesAsync(client, "2026-10-01", "2026-10-31", publicTransit);

        // 대분류: 교통 = 300 + 100 + 400 + 200 = 1000 (하위 포함). 금액이 같으면 이름순 (교통 < 식비)
        Assert.Equal(
            [new CategoryExpenseDto(transport, "교통", 1000m, 50m, true, false), new CategoryExpenseDto(food, "식비", 1000m, 50m, false, false)],
            roots);
        // 교통 아래: 택시 400, 대중교통 400(버스 300 + 직접 100), 교통 직접 200. 비율은 교통 합계 1000 기준
        Assert.Equal(
            [
                new CategoryExpenseDto(publicTransit, "대중교통", 400m, 40m, true, false),
                new CategoryExpenseDto(taxi, "택시", 400m, 40m, false, false),
                new CategoryExpenseDto(transport, "교통", 200m, 20m, false, true),
            ],
            underTransport);
        // 대중교통 아래: 버스 300, 대중교통 직접 100. 버스는 더 펼칠 하위 분류가 없다
        Assert.Equal(
            [new CategoryExpenseDto(bus, "버스", 300m, 75m, false, false), new CategoryExpenseDto(publicTransit, "대중교통", 100m, 25m, false, true)],
            underTransit);
    }

    [Fact]
    public async Task Categories_WithUnknownParent_Returns400()
    {
        var (client, _, _) = await NewUserAsync();

        var response = await client.GetAsync("/api/statistics/categories?from=2026-10-01&to=2026-10-31&parentId=999999");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- 월별 합계 ----

    [Fact]
    public async Task Monthly_ReturnsEveryMonthInRangeAcrossYears()
    {
        var (client, food, salary) = await NewUserAsync();
        await CreateAsync(client, "2026-11-14", "Expense", food, 777);       // from 하루 전 → 제외
        await CreateAsync(client, "2026-11-15", "Expense", food, 100);
        await CreateAsync(client, "2026-11-30", "Income", salary, 1000);
        await CreateAsync(client, "2027-01-10", "Expense", food, 50.5m);
        await CreateAsync(client, "2027-01-11", "Expense", food, 888);       // to 다음 날 → 제외

        var months = await MonthlyAsync(client, "2026-11-15", "2027-01-10");

        // 거래 없는 12월도 0으로 들어 있고, 해를 넘어도 오래된 달부터 순서대로
        Assert.Equal(
            [new MonthlyTotalDto(2026, 11, 1000m, 100m), new MonthlyTotalDto(2026, 12, 0m, 0m), new MonthlyTotalDto(2027, 1, 0m, 50.5m)],
            months);
    }

    [Theory]
    [InlineData("2024-01-01", "2026-12-31", HttpStatusCode.OK)]          // 36개월
    [InlineData("2024-01-01", "2027-01-01", HttpStatusCode.BadRequest)]  // 37개월
    public async Task Monthly_AllowsUpTo36Months(string from, string to, HttpStatusCode expected)
    {
        var (client, _, _) = await NewUserAsync();

        var response = await client.GetAsync($"/api/statistics/monthly?from={from}&to={to}");

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/statistics/categories?from=2026-10-31&to=2026-10-01")]
    [InlineData("/api/statistics/monthly?from=2026-10-31&to=2026-10-01")]
    [InlineData("/api/statistics/categories?to=2026-10-31")]
    public async Task CategoriesAndMonthly_WithInvalidPeriod_Returns400(string url)
    {
        var (client, _, _) = await NewUserAsync();

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- 테스트 도우미 ----

    private record CategoryExpenseDto(int CategoryId, string CategoryName, decimal Amount, decimal Ratio, bool HasChildren, bool IsDirect);

    private record MonthlyTotalDto(int Year, int Month, decimal Income, decimal Expense);

    private static async Task<int> CategoryIdAsync(HttpClient client, string name) =>
        (await client.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == name).Id;

    // parentId가 있으면 그 카테고리 바로 아래 단계
    private static async Task<List<CategoryExpenseDto>> CategoriesAsync(HttpClient client, string from, string to, int? parentId = null) =>
        (await client.GetFromJsonAsync<List<CategoryExpenseDto>>(
            $"/api/statistics/categories?from={from}&to={to}" + (parentId is null ? "" : $"&parentId={parentId}")))!;

    private static async Task<int> CreateCategoryAsync(HttpClient client, string name, int parentId)
    {
        var response = await client.PostAsJsonAsync("/api/categories", new { name, parentId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CategoryDto>())!.Id;
    }

    private record ShareDto(int? CategoryId, string Name, decimal Amount, decimal Ratio);

    private record SharesDto(decimal Total, List<ShareDto> Items);

    private record SeriesDto(int? CategoryId, string Name);

    private record MonthRowDto(int Year, int Month, List<decimal> Amounts);

    private record CategoryMonthlyDto(List<SeriesDto> Series, List<MonthRowDto> Months);

    [Fact]
    public async Task CategoryShares_TakesTopAndFoldsRestIntoOther()
    {
        var (client, food, _) = await NewUserAsync();
        var transport = await CategoryIdAsync(client, "교통");
        var shopping = await CategoryIdAsync(client, "쇼핑");
        var bus = await CreateCategoryAsync(client, "버스", transport); // 교통의 하위 분류 → 교통에 합산
        await CreateAsync(client, "2026-10-01", "Expense", food, 6000);
        await CreateAsync(client, "2026-10-02", "Expense", transport, 1000);
        await CreateAsync(client, "2026-10-03", "Expense", bus, 2000);
        await CreateAsync(client, "2026-10-04", "Expense", shopping, 1000);

        var shares = (await client.GetFromJsonAsync<SharesDto>("/api/statistics/categories/top?from=2026-10-01&to=2026-10-31&top=2"))!;

        Assert.Equal(10000m, shares.Total);
        Assert.Equal(["식비", "교통", "기타"], shares.Items.Select(i => i.Name));
        Assert.Equal(3000m, shares.Items[1].Amount); // 교통 1,000 + 버스 2,000
        Assert.Equal(30m, shares.Items[1].Ratio);
        Assert.Null(shares.Items[2].CategoryId); // "기타"는 카테고리가 아니다
        Assert.Equal(1000m, shares.Items[2].Amount);
    }

    [Fact]
    public async Task CategoryMonthly_RanksByWholeRangeAndFillsEmptyMonths()
    {
        var (client, food, _) = await NewUserAsync();
        var transport = await CategoryIdAsync(client, "교통");
        var shopping = await CategoryIdAsync(client, "쇼핑");
        await CreateAsync(client, "2026-09-10", "Expense", food, 1000);
        await CreateAsync(client, "2026-09-11", "Expense", transport, 5000);
        await CreateAsync(client, "2026-11-10", "Expense", food, 9000); // 10월은 비어 있다
        await CreateAsync(client, "2026-11-11", "Expense", shopping, 100);

        var monthly = (await client.GetFromJsonAsync<CategoryMonthlyDto>("/api/statistics/categories/monthly?from=2026-09-01&to=2026-11-30&top=2"))!;

        // 기간 전체: 식비 10,000 > 교통 5,000 > 쇼핑 100(기타). 달마다 1등이 달라도 순서는 전체 기준
        Assert.Equal(["식비", "교통", "기타"], monthly.Series.Select(s => s.Name));
        Assert.Equal(3, monthly.Months.Count);
        Assert.Equal([1000m, 5000m, 0m], monthly.Months[0].Amounts);
        Assert.Equal([0m, 0m, 0m], monthly.Months[1].Amounts); // 거래 없는 달도 0으로
        Assert.Equal([9000m, 0m, 100m], monthly.Months[2].Amounts);
    }

    [Fact]
    public async Task CategoryMonthly_WithoutRemainder_HasNoOtherSeries()
    {
        var (client, food, _) = await NewUserAsync();
        await CreateAsync(client, "2026-10-01", "Expense", food, 1000);

        var monthly = (await client.GetFromJsonAsync<CategoryMonthlyDto>("/api/statistics/categories/monthly?from=2026-10-01&to=2026-10-31"))!;

        Assert.Equal(["식비"], monthly.Series.Select(s => s.Name));
    }

    [Fact]
    public async Task CategoryShares_RejectsTopOutOfRange()
    {
        var (client, _, _) = await NewUserAsync();

        var response = await client.GetAsync("/api/statistics/categories/top?from=2026-10-01&to=2026-10-31&top=6");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private record MonthlyFullDto(int Year, int Month, decimal Income, decimal Expense, decimal? SavingRate, decimal TotalAssets);

    [Fact]
    public async Task Monthly_IncludesSavingRateAndCumulativeTotalAssets()
    {
        var (client, food, salary) = await NewUserAsync();
        await CreateAsync(client, "2026-08-20", "Income", salary, 1000); // 범위 전: 누적 출발점에만 들어간다
        await CreateAsync(client, "2026-09-05", "Income", salary, 3000);
        await CreateAsync(client, "2026-09-10", "Expense", food, 1000.50m); // 9월 저축률 (3000 − 1000.5) ÷ 3000 = 66.65 → 66.7
        await CreateAsync(client, "2026-10-10", "Expense", food, 500); // 10월은 수입 0 → 저축률 null

        var months = (await client.GetFromJsonAsync<List<MonthlyFullDto>>("/api/statistics/monthly?from=2026-09-01&to=2026-10-31"))!;

        Assert.Equal(66.7m, months[0].SavingRate);
        Assert.Equal(2999.50m, months[0].TotalAssets); // 1000 + 3000 − 1000.5
        Assert.Null(months[1].SavingRate);
        Assert.Equal(2499.50m, months[1].TotalAssets);
    }

    private record WeekdayDto(string Weekday, int DayCount, decimal Total, decimal Average);

    private record TransactionDto(int Id, string Date, string Type, decimal Amount, string? Memo);

    [Fact]
    public async Task Weekdays_AveragesOverEveryOccurrenceOfTheWeekday()
    {
        var (client, food, salary) = await NewUserAsync();
        // 2026-10-05(월) ~ 2026-10-18(일): 2주 → 요일마다 2번씩
        await CreateAsync(client, "2026-10-05", "Expense", food, 1000); // 월
        await CreateAsync(client, "2026-10-12", "Expense", food, 2001); // 월 → 합계 3001, 평균 1500.5 → 1501 (반올림)
        await CreateAsync(client, "2026-10-07", "Expense", food, 500); // 수 (다른 수요일은 0원이라 평균 250)
        await CreateAsync(client, "2026-10-06", "Income", salary, 99999); // 수입은 제외

        var weekdays = (await client.GetFromJsonAsync<List<WeekdayDto>>("/api/statistics/weekdays?from=2026-10-05&to=2026-10-18"))!;

        Assert.Equal(["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"], weekdays.Select(w => w.Weekday));
        Assert.All(weekdays, w => Assert.Equal(2, w.DayCount));
        Assert.Equal(3001m, weekdays[0].Total);
        Assert.Equal(1501m, weekdays[0].Average);
        Assert.Equal(250m, weekdays[2].Average);
        Assert.Equal(0m, weekdays[1].Average);
    }

    [Fact]
    public async Task TopExpenses_ReturnsLargestFirstLimitedToCount()
    {
        var (client, food, salary) = await NewUserAsync();
        await CreateAsync(client, "2026-10-01", "Expense", food, 3000);
        await CreateAsync(client, "2026-10-02", "Expense", food, 9000);
        await CreateAsync(client, "2026-10-03", "Expense", food, 5000);
        await CreateAsync(client, "2026-10-04", "Income", salary, 99999); // 수입은 제외
        await CreateAsync(client, "2026-11-01", "Expense", food, 99999); // 기간 밖

        var top = await client.GetFromJsonAsync<List<TransactionDto>>("/api/statistics/top-expenses?from=2026-10-01&to=2026-10-31&count=2");

        Assert.Equal([9000m, 5000m], top!.Select(t => t.Amount));
    }

    [Fact]
    public async Task TopExpenses_RejectsCountOutOfRange()
    {
        var (client, _, _) = await NewUserAsync();

        var response = await client.GetAsync("/api/statistics/top-expenses?from=2026-10-01&to=2026-10-31&count=21");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private record DailyTotalDto(string Date, decimal Income, decimal Expense, decimal CumulativeExpense);

    [Fact]
    public async Task Daily_FillsEveryDayAndAccumulatesExpense()
    {
        var (client, food, salary) = await NewUserAsync();
        await CreateAsync(client, "2026-10-01", "Expense", food, 1000.50m);
        await CreateAsync(client, "2026-10-01", "Income", salary, 500);
        await CreateAsync(client, "2026-10-03", "Expense", food, 2000);
        await CreateAsync(client, "2026-10-04", "Expense", food, 999999); // 기간 밖

        var days = await DailyAsync(client, "2026-10-01", "2026-10-03");

        Assert.Equal(["2026-10-01", "2026-10-02", "2026-10-03"], days.Select(d => d.Date));
        Assert.Equal(500m, days[0].Income);
        Assert.Equal(1000.50m, days[0].Expense);
        Assert.Equal(0m, days[1].Expense); // 거래 없는 날은 0
        Assert.Equal(1000.50m, days[1].CumulativeExpense); // 누적은 그대로 이어진다
        Assert.Equal(3000.50m, days[2].CumulativeExpense);
    }

    [Fact]
    public async Task Daily_RejectsMoreThan366Days()
    {
        var (client, _, _) = await NewUserAsync();

        var response = await client.GetAsync("/api/statistics/daily?from=2026-01-01&to=2027-01-02");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<List<DailyTotalDto>> DailyAsync(HttpClient client, string from, string to) =>
        (await client.GetFromJsonAsync<List<DailyTotalDto>>($"/api/statistics/daily?from={from}&to={to}"))!;

    private static async Task<List<MonthlyTotalDto>> MonthlyAsync(HttpClient client, string from, string to) =>
        (await client.GetFromJsonAsync<List<MonthlyTotalDto>>($"/api/statistics/monthly?from={from}&to={to}"))!;

    private record SharesWithExcludedDto(decimal Total, decimal ExcludedTotal, List<ShareDto> Items);

    // 통계에서 뺀 카테고리 (결정 D43): 다음 순위가 올라오고 비율은 남은 금액 기준. 총지출은 그대로
    [Fact]
    public async Task ExcludedCategory_IsReplacedByNextRankAndRatiosAreRecalculated()
    {
        const string period = "from=2026-10-01&to=2026-10-31";
        var (client, food, _) = await NewUserAsync();
        // 대분류 6개가 아니라 top=1로 "다음 순위가 올라오는지" 확인한다. 식비의 하위 분류도 함께 빠져야 한다
        var foodChild = await CreateCategoryAsync(client, "가족 생활비", food);
        var transport = await CategoryIdAsync(client, "교통");
        var culture = await CategoryIdAsync(client, "문화·여가");
        await CreateAsync(client, "2026-10-01", "Expense", food, 1000);
        await CreateAsync(client, "2026-10-02", "Expense", foodChild, 900000);
        await CreateAsync(client, "2026-10-03", "Expense", transport, 750);
        await CreateAsync(client, "2026-10-04", "Expense", culture, 250);
        Task<SharesWithExcludedDto?> TopAsync() => client.GetFromJsonAsync<SharesWithExcludedDto>($"/api/statistics/categories/top?{period}&top=1");
        Assert.Equal(("식비", 0m), ((await TopAsync())!.Items[0].Name, (await TopAsync())!.ExcludedTotal));

        (await client.PutAsJsonAsync($"/api/categories/{food}/statistics", new { excluded = true })).EnsureSuccessStatusCode();

        var shares = (await TopAsync())!;
        Assert.Equal((1000m, 901000m), (shares.Total, shares.ExcludedTotal));
        Assert.Equal([new ShareDto(transport, "교통", 750m, 75m), new ShareDto(null, "기타", 250m, 25m)], shares.Items);
        Assert.Equal(["교통", "문화·여가"], (await CategoriesAsync(client, "2026-10-01", "2026-10-31")).Select(c => c.CategoryName));
        var monthly = await client.GetFromJsonAsync<CategoryMonthlyDto>($"/api/statistics/categories/monthly?{period}&top=1");
        Assert.Equal(["교통", "기타"], monthly!.Series.Select(s => s.Name));
        var largest = await client.GetFromJsonAsync<List<TransactionDto>>($"/api/statistics/top-expenses?{period}");
        Assert.Equal([750m, 250m], largest!.Select(t => t.Amount));
        Assert.Equal(902000m, (await SummaryAsync(client, "2026-10-01", "2026-10-31")).Expense);

        // 하위 분류만 빼면 상위 카테고리는 남은 금액으로 보인다
        await client.PutAsJsonAsync($"/api/categories/{food}/statistics", new { excluded = false });
        await client.PutAsJsonAsync($"/api/categories/{foodChild}/statistics", new { excluded = true });
        Assert.Equal(new ShareDto(food, "식비", 1000m, 50m), (await TopAsync())!.Items[0]);
    }

    [Fact]
    public async Task ExcludeCategory_RejectsIncomeAndMissingValue()
    {
        var (client, food, salary) = await NewUserAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/categories/{salary}/statistics", new { excluded = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/categories/{food}/statistics", new { })).StatusCode);
    }

    private async Task<(HttpClient Client, int Food, int Salary)> NewUserAsync()
    {
        var client = await _server.RegisterAndLoginAsync();
        var categories = (await client.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!;
        return (client, categories.Single(c => c.Name == "식비").Id, categories.Single(c => c.Name == "급여").Id);
    }

    private static async Task CreateAsync(HttpClient client, string date, string type, int categoryId, decimal amount)
    {
        var response = await client.PostAsJsonAsync("/api/transactions", new { date, type, categoryId, amount });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<SummaryDto> SummaryAsync(HttpClient client, string from, string to) =>
        (await client.GetFromJsonAsync<SummaryDto>($"/api/statistics/summary?from={from}&to={to}"))!;
}
