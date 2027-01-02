using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Finora.Api.Tests;

// 저금 API (결정 D24): 등록·수정·상태, 기존 금액(Opening), 종류별 기록 규칙, 만기 수령·중도해지, 이자 → 가계부 수입 연결.
// 다른 사용자 데이터 접근은 UserIsolationTests에서 확인한다.
public class SavingApiTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private readonly WebApplicationFactory<Program> _server =
        factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000"));

    private record CategoryDto(int Id, string Name, string Type);

    private record SavingDto(
        int Id, string Name, string Kind, decimal? TargetAmount, string StartDate, string? MaturityDate, decimal? InterestRate,
        string InterestMethod, string TaxType, bool IsHighIncome, decimal TaxRate, string? PaymentType, decimal? PlannedAmount, string Status, decimal Balance, CalculationDto? Calculation = null);

    private record CalculationDto(
        decimal PaidPrincipal, decimal? ExpectedPrincipal, decimal? ExpectedInterest, decimal? ExpectedTax, decimal? ExpectedReceive,
        decimal? AmountProgress, decimal? TimeProgress, decimal? MonthlyRequired, decimal? PlannedToDate, decimal? PlanDifference);

    private record EntryDto(int Id, string Date, string Type, decimal Amount, string? Memo, int? TransactionId, int? CategoryId, string? CategoryName);

    private record PointDto(string Date, decimal Balance);

    private record WeekDto(int Week, string Date, decimal Amount, decimal Total, string Status);

    private record DetailDto(SavingDto Saving, List<EntryDto> Entries, List<PointDto> BalanceHistory, List<WeekDto>? WeeklyPlan = null);

    // 종류별 최소 입력 (가짜 데이터)
    private static object Free(decimal? openingAmount = null) =>
        new { name = "여행 자금", kind = "Free", startDate = "2026-01-01", targetAmount = 3000000, openingAmount };

    private static object Installment(decimal? openingAmount = null) => new
    {
        name = "테스트 적금", kind = "Installment", startDate = "2026-01-10", maturityDate = "2027-01-10",
        interestRate = 4.5, paymentType = "Fixed", plannedAmount = 300000, openingAmount,
    };

    private static object Deposit(decimal? openingAmount = null) => new
    {
        name = "테스트 예금", kind = "Deposit", startDate = "2026-02-01", maturityDate = "2027-02-01",
        interestRate = 3.2, plannedAmount = 999, paymentType = "Fixed", openingAmount,
    };

    // ---- 저금 등록·수정·상태 ----

    [Fact]
    public async Task Create_AppliesDefaultsAndDropsFieldsOfOtherKinds()
    {
        var client = await _server.RegisterAndLoginAsync();

        var saving = await CreateSavingAsync(client, Deposit());

        Assert.Equal("Active", saving.Status);
        Assert.Equal("Simple", saving.InterestMethod);
        Assert.Equal("General", saving.TaxType);
        Assert.Equal(15.4m, saving.TaxRate);
        // 예금에는 납입 방식·계획 금액이 없다 → 보내도 저장하지 않는다
        Assert.Null(saving.PaymentType);
        Assert.Null(saving.PlannedAmount);
        Assert.Equal(0m, saving.Balance);
    }

    [Fact]
    public async Task TaxType_MutualLowRate_RateFollowsStartDateAndIncome()
    {
        var client = await _server.RegisterAndLoginAsync();
        // 2026년 가입 + 총급여 7천만 원 초과 → 5% 분리과세(실제 6.4%) (결정 D32)
        var body = new
        {
            name = "조합 예금", kind = "Deposit", startDate = "2026-03-01", maturityDate = "2027-03-01",
            interestRate = 3.0, taxType = "MutualLowRate", isHighIncome = true,
        };

        var saving = await CreateSavingAsync(client, body);

        Assert.Equal("MutualLowRate", saving.TaxType);
        Assert.True(saving.IsHighIncome);
        Assert.Equal(6.4m, saving.TaxRate);

        // 가입일을 2025년으로 고치면 세율도 다시 계산된다 → 1.4%
        var changed = await client.PutAsJsonAsync($"/api/savings/{saving.Id}", new
        {
            name = "조합 예금", kind = "Deposit", startDate = "2025-12-01", maturityDate = "2026-12-01",
            interestRate = 3.0, taxType = "MutualLowRate", isHighIncome = true,
        });
        Assert.Equal(1.4m, (await changed.Content.ReadFromJsonAsync<SavingDto>())!.TaxRate);

        // 일반과세로 바꾸면 소득 구분은 의미가 없어서 false로 저장된다
        var general = await client.PutAsJsonAsync($"/api/savings/{saving.Id}", new
        {
            name = "조합 예금", kind = "Deposit", startDate = "2026-03-01", maturityDate = "2027-03-01",
            interestRate = 3.0, taxType = "General", isHighIncome = true,
        });
        var generalSaving = (await general.Content.ReadFromJsonAsync<SavingDto>())!;
        Assert.False(generalSaving.IsHighIncome);
        Assert.Equal(15.4m, generalSaving.TaxRate);
    }

    [Fact]
    public async Task Create_WithOpeningAmount_AddsOneOpeningEntryOnStartDate()
    {
        var client = await _server.RegisterAndLoginAsync();

        var saving = await CreateSavingAsync(client, Installment(openingAmount: 1500000));
        var detail = await DetailAsync(client, saving.Id);

        Assert.Equal(1500000m, saving.Balance);
        var opening = Assert.Single(detail.Entries);
        Assert.Equal("Opening", opening.Type);
        Assert.Equal("2026-01-10", opening.Date);
        // 누적 그래프 점도 함께 온다
        Assert.Equal(new PointDto("2026-01-10", 1500000m), Assert.Single(detail.BalanceHistory));
    }

    [Fact]
    public async Task Create_ReturnsCalculation()
    {
        var client = await _server.RegisterAndLoginAsync();

        // 월 30만 원 × 12회, 연 4.5% 단리 → 30만 × 0.045/12 × 78 = 87,750, 세금 13,513 (버림), 수령 3,674,237
        // (계산 자체는 SavingCalculatorTests에서 자세히 확인한다. 여기서는 응답에 잘 실려 오는지만)
        var saving = await CreateSavingAsync(client, Installment(openingAmount: 600000));

        var calculation = Assert.IsType<CalculationDto>(saving.Calculation);
        Assert.Equal(600000m, calculation.PaidPrincipal);
        Assert.Equal(3600000m, calculation.ExpectedPrincipal);
        Assert.Equal(87750m, calculation.ExpectedInterest);
        Assert.Equal(13513m, calculation.ExpectedTax);
        Assert.Equal(3674237m, calculation.ExpectedReceive);
        Assert.Equal(16.7m, calculation.AmountProgress);
    }

    [Fact]
    public async Task Update_SyncsOpeningEntry()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Free(openingAmount: 100000));

        var changed = await client.PutAsJsonAsync($"/api/savings/{saving.Id}", Free(openingAmount: 250000));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(250000m, (await DetailAsync(client, saving.Id)).Saving.Balance);

        // 기존 금액을 비우면 Opening 기록이 지워진다
        var removed = await client.PutAsJsonAsync($"/api/savings/{saving.Id}", Free());
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Empty((await DetailAsync(client, saving.Id)).Entries);
    }

    [Fact]
    public async Task Update_CannotChangeKind()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Free());

        var response = await client.PutAsJsonAsync($"/api/savings/{saving.Id}", Installment());

        await AssertFieldErrorAsync(response, "Kind");
    }

    [Fact]
    public async Task Create_ValidatesKindSpecificFields()
    {
        var client = await _server.RegisterAndLoginAsync();

        var noMaturity = await client.PostAsJsonAsync("/api/savings",
            new { name = "예금", kind = "Deposit", startDate = "2026-01-01", interestRate = 3 });
        var maturityBeforeStart = await client.PostAsJsonAsync("/api/savings",
            new { name = "예금", kind = "Deposit", startDate = "2026-01-01", maturityDate = "2025-12-31", interestRate = 3 });
        var noRate = await client.PostAsJsonAsync("/api/savings",
            new { name = "예금", kind = "Deposit", startDate = "2026-01-01", maturityDate = "2027-01-01" });
        var noPaymentType = await client.PostAsJsonAsync("/api/savings",
            new { name = "적금", kind = "Installment", startDate = "2026-01-01", maturityDate = "2027-01-01", interestRate = 3 });
        var fixedWithoutAmount = await client.PostAsJsonAsync("/api/savings",
            new { name = "적금", kind = "Installment", startDate = "2026-01-01", maturityDate = "2027-01-01", interestRate = 3, paymentType = "Fixed" });
        var badOpening = await client.PostAsJsonAsync("/api/savings", Free(openingAmount: -1));
        var missing = await client.PostAsJsonAsync("/api/savings", new { name = "이름만" });

        await AssertFieldErrorAsync(noMaturity, "MaturityDate");
        await AssertFieldErrorAsync(maturityBeforeStart, "MaturityDate");
        await AssertFieldErrorAsync(noRate, "InterestRate");
        await AssertFieldErrorAsync(noPaymentType, "PaymentType");
        await AssertFieldErrorAsync(fixedWithoutAmount, "PlannedAmount");
        await AssertFieldErrorAsync(badOpening, "OpeningAmount");
        await AssertFieldErrorAsync(missing, "Kind");
    }

    [Fact]
    public async Task UpdateStatus_InstallmentWithMoneyCannotBeCompletedDirectly()
    {
        var client = await _server.RegisterAndLoginAsync();
        var installment = await CreateSavingAsync(client, Installment(openingAmount: 300000));
        var free = await CreateSavingAsync(client, Free(openingAmount: 300000));

        var installmentDone = await client.PutAsJsonAsync($"/api/savings/{installment.Id}/status", new { status = "Completed" });
        var installmentArchived = await client.PutAsJsonAsync($"/api/savings/{installment.Id}/status", new { status = "Archived" });
        var freeDone = await client.PutAsJsonAsync($"/api/savings/{free.Id}/status", new { status = "Completed" });

        Assert.Equal(HttpStatusCode.Conflict, installmentDone.StatusCode);
        Assert.Equal("Archived", (await installmentArchived.Content.ReadFromJsonAsync<SavingDto>())!.Status);
        Assert.Equal("Completed", (await freeDone.Content.ReadFromJsonAsync<SavingDto>())!.Status);
    }

    [Fact]
    public async Task GetAll_ListsActiveFirstWithBalance()
    {
        var client = await _server.RegisterAndLoginAsync();
        var archived = await CreateSavingAsync(client, Free(openingAmount: 1000));
        await client.PutAsJsonAsync($"/api/savings/{archived.Id}/status", new { status = "Archived" });
        var active = await CreateSavingAsync(client, Free(openingAmount: 2000));

        var list = (await client.GetFromJsonAsync<List<SavingDto>>("/api/savings"))!;

        Assert.Equal([active.Id, archived.Id], list.Select(s => s.Id));
        Assert.Equal(2000m, list[0].Balance);
    }

    // ---- 기록: 종류별 규칙 ----

    [Fact]
    public async Task FreeSaving_DepositAndWithdrawUpToBalance()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Free());

        await AddEntryAsync(client, saving.Id, new { date = "2026-03-01", type = "Deposit", amount = 50000 }, HttpStatusCode.Created);
        await AddEntryAsync(client, saving.Id, new { date = "2026-03-05", type = "Withdrawal", amount = 20000 }, HttpStatusCode.Created);
        var tooMuch = await client.PostAsJsonAsync($"/api/savings/{saving.Id}/entries",
            new { date = "2026-03-06", type = "Withdrawal", amount = 30001 });

        await AssertFieldErrorAsync(tooMuch, "Amount");
        Assert.Equal(30000m, (await DetailAsync(client, saving.Id)).Saving.Balance);
    }

    [Fact]
    public async Task Entries_RejectOpeningTypeAndDateBeforeStart()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Free());

        var opening = await client.PostAsJsonAsync($"/api/savings/{saving.Id}/entries", new { date = "2026-03-01", type = "Opening", amount = 1000 });
        var early = await client.PostAsJsonAsync($"/api/savings/{saving.Id}/entries", new { date = "2025-12-31", type = "Deposit", amount = 1000 });
        var badAmount = await client.PostAsJsonAsync($"/api/savings/{saving.Id}/entries", new { date = "2026-03-01", type = "Deposit", amount = 10.555 });

        await AssertFieldErrorAsync(opening, "Type");
        await AssertFieldErrorAsync(early, "Date");
        await AssertFieldErrorAsync(badAmount, "Amount");
    }

    [Fact]
    public async Task Installment_CannotWithdraw()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Installment(openingAmount: 600000));

        await AddEntryAsync(client, saving.Id, new { date = "2026-03-10", type = "Deposit", amount = 300000 }, HttpStatusCode.Created);
        var withdraw = await client.PostAsJsonAsync($"/api/savings/{saving.Id}/entries", new { date = "2026-03-11", type = "Withdrawal", amount = 1000 });

        await AssertFieldErrorAsync(withdraw, "Type");
    }

    [Fact]
    public async Task Deposit_AllowsOnlyOnePrincipal()
    {
        var client = await _server.RegisterAndLoginAsync();
        var fresh = await CreateSavingAsync(client, Deposit());
        var joined = await CreateSavingAsync(client, Deposit(openingAmount: 5000000));

        await AddEntryAsync(client, fresh.Id, new { date = "2026-02-01", type = "Deposit", amount = 5000000 }, HttpStatusCode.Created);
        await AddEntryAsync(client, fresh.Id, new { date = "2026-02-02", type = "Deposit", amount = 1000 }, HttpStatusCode.Conflict);
        // 기존 금액(Opening)이 원금이면 입금을 더 할 수 없다
        await AddEntryAsync(client, joined.Id, new { date = "2026-02-02", type = "Deposit", amount = 1000 }, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Entries_CannotBeAddedToArchivedSaving()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Free());
        await client.PutAsJsonAsync($"/api/savings/{saving.Id}/status", new { status = "Archived" });

        await AddEntryAsync(client, saving.Id, new { date = "2026-03-01", type = "Deposit", amount = 1000 }, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task OpeningEntry_CannotBeEditedOrDeletedThroughEntries()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Free(openingAmount: 1000));
        var opening = (await DetailAsync(client, saving.Id)).Entries.Single();

        var update = await client.PutAsJsonAsync($"/api/savings/{saving.Id}/entries/{opening.Id}", new { date = "2026-01-01", type = "Opening", amount = 5 });
        var delete = await client.DeleteAsync($"/api/savings/{saving.Id}/entries/{opening.Id}");

        Assert.Equal(HttpStatusCode.Conflict, update.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
    }

    [Fact]
    public async Task Deposits_DoNotAffectLedger()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Free(openingAmount: 100000));

        await AddEntryAsync(client, saving.Id, new { date = "2026-03-01", type = "Deposit", amount = 50000 }, HttpStatusCode.Created);
        await AddEntryAsync(client, saving.Id, new { date = "2026-03-02", type = "Withdrawal", amount = 10000 }, HttpStatusCode.Created);

        // 입금·출금은 이미 가진 돈을 옮기는 것이라 가계부 수입·지출이 아니다 (결정 D24)
        var monthly = await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3");
        Assert.Equal(0, monthly.GetProperty("days").GetArrayLength());
    }

    // ---- 이자 → 가계부 수입 ----

    [Fact]
    public async Task Interest_ByDefaultCreatesLinkedIncomeInInterestCategory()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Free(openingAmount: 100000));

        var entry = await AddEntryAsync(client, saving.Id, new { date = "2026-03-31", type = "Interest", amount = 1234 }, HttpStatusCode.Created);

        Assert.NotNull(entry!.TransactionId);
        Assert.Equal("이자", entry.CategoryName);
        var monthly = await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3");
        Assert.Equal(1234m, monthly.GetProperty("income").GetDecimal());
        var transaction = monthly.GetProperty("days")[0].GetProperty("transactions")[0];
        Assert.Equal(entry.TransactionId, transaction.GetProperty("id").GetInt32());
        Assert.Equal("여행 자금 이자", transaction.GetProperty("memo").GetString());
        // 이자는 저금 현재 금액에도 더해진다
        Assert.Equal(101234m, (await DetailAsync(client, saving.Id)).Saving.Balance);
    }

    [Fact]
    public async Task Interest_WithoutIncome_CreatesNoTransaction()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Free());

        var entry = await AddEntryAsync(client, saving.Id,
            new { date = "2026-03-31", type = "Interest", amount = 500, recordAsIncome = false }, HttpStatusCode.Created);

        Assert.Null(entry!.TransactionId);
        var monthly = await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3");
        Assert.Equal(0m, monthly.GetProperty("income").GetDecimal());
    }

    [Fact]
    public async Task Interest_RejectsExpenseCategory()
    {
        var client = await _server.RegisterAndLoginAsync();
        var food = (await client.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "식비").Id;
        var saving = await CreateSavingAsync(client, Free());

        var response = await client.PostAsJsonAsync($"/api/savings/{saving.Id}/entries",
            new { date = "2026-03-31", type = "Interest", amount = 500, categoryId = food });

        await AssertFieldErrorAsync(response, "CategoryId");
    }

    [Fact]
    public async Task Interest_UpdateAndDelete_ChangeLinkedTransactionTogether()
    {
        var client = await _server.RegisterAndLoginAsync();
        var salary = (await client.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "급여").Id;
        var saving = await CreateSavingAsync(client, Free());
        var entry = await AddEntryAsync(client, saving.Id, new { date = "2026-03-31", type = "Interest", amount = 1000 }, HttpStatusCode.Created);

        // 수정: 날짜·금액·카테고리가 거래에도 반영된다
        var updated = await client.PutAsJsonAsync($"/api/savings/{saving.Id}/entries/{entry!.Id}",
            new { date = "2026-04-01", type = "Interest", amount = 2000, categoryId = salary, memo = "4월 이자" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(0m, (await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3")).GetProperty("income").GetDecimal());
        var april = await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=4");
        Assert.Equal(2000m, april.GetProperty("income").GetDecimal());
        var transaction = april.GetProperty("days")[0].GetProperty("transactions")[0];
        Assert.Equal("급여", transaction.GetProperty("categoryName").GetString());
        Assert.Equal("4월 이자", transaction.GetProperty("memo").GetString());

        // 가계부 기록을 끄면 거래가 지워지고, 다시 켜면 새로 만들어진다
        var off = await client.PutAsJsonAsync($"/api/savings/{saving.Id}/entries/{entry.Id}",
            new { date = "2026-04-01", type = "Interest", amount = 2000, recordAsIncome = false });
        Assert.Null((await off.Content.ReadFromJsonAsync<EntryDto>())!.TransactionId);
        Assert.Equal(0m, (await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=4")).GetProperty("income").GetDecimal());
        var on = await client.PutAsJsonAsync($"/api/savings/{saving.Id}/entries/{entry.Id}",
            new { date = "2026-04-01", type = "Interest", amount = 2000 });
        Assert.Equal("이자", (await on.Content.ReadFromJsonAsync<EntryDto>())!.CategoryName);

        // 삭제: 연결된 거래도 함께 지워진다
        var delete = await client.DeleteAsync($"/api/savings/{saving.Id}/entries/{entry.Id}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(0m, (await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=4")).GetProperty("income").GetDecimal());
    }

    [Fact]
    public async Task DeleteSaving_AlsoDeletesLinkedInterestTransactions()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Free(openingAmount: 1000));
        await AddEntryAsync(client, saving.Id, new { date = "2026-03-31", type = "Interest", amount = 100 }, HttpStatusCode.Created);

        var delete = await client.DeleteAsync($"/api/savings/{saving.Id}");

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/savings/{saving.Id}")).StatusCode);
        Assert.Equal(0m, (await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3")).GetProperty("income").GetDecimal());
    }

    // ---- 만기 수령·중도해지 ----

    [Fact]
    public async Task Close_Maturity_AddsInterestAndWithdrawsEverything()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Installment(openingAmount: 3000000));
        await AddEntryAsync(client, saving.Id, new { date = "2026-11-10", type = "Deposit", amount = 300000 }, HttpStatusCode.Created);

        var response = await client.PostAsJsonAsync($"/api/savings/{saving.Id}/close",
            new { type = "Maturity", date = "2027-01-10", interest = 50000 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = (await response.Content.ReadFromJsonAsync<DetailDto>())!;
        Assert.Equal("Completed", detail.Saving.Status);
        Assert.Equal(0m, detail.Saving.Balance);
        var withdrawal = detail.Entries.Single(e => e.Type == "Withdrawal");
        Assert.Equal(3350000m, withdrawal.Amount); // 원금 330만 + 이자 5만
        Assert.Equal("만기 수령", withdrawal.Memo);
        var interest = detail.Entries.Single(e => e.Type == "Interest");
        Assert.NotNull(interest.TransactionId);
        var january = await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2027&month=1");
        Assert.Equal(50000m, january.GetProperty("income").GetDecimal());
        // 가계부 이자 수입 메모에는 저금 이름이 붙는다 (기록 메모는 "만기 수령 이자")
        Assert.Equal("만기 수령 이자", interest.Memo);
        var ledgerMemo = january.GetProperty("days")[0].GetProperty("transactions")[0].GetProperty("memo").GetString();
        Assert.Equal($"{saving.Name} 만기 수령 이자", ledgerMemo);

        // 끝난 저금은 다시 해지하거나 기록을 더할 수 없다
        var again = await client.PostAsJsonAsync($"/api/savings/{saving.Id}/close", new { type = "Maturity", date = "2027-01-10" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Close_CancelWithoutInterest_OnlyWithdraws()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Deposit(openingAmount: 5000000));

        var response = await client.PostAsJsonAsync($"/api/savings/{saving.Id}/close", new { type = "Cancel", date = "2026-06-01" });

        var detail = (await response.Content.ReadFromJsonAsync<DetailDto>())!;
        Assert.DoesNotContain(detail.Entries, e => e.Type == "Interest");
        Assert.Equal("중도해지", detail.Entries.Single(e => e.Type == "Withdrawal").Memo);
        Assert.Equal(0m, detail.Saving.Balance);
    }

    [Fact]
    public async Task Close_FreeSaving_Returns409()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Free(openingAmount: 1000));

        var response = await client.PostAsJsonAsync($"/api/savings/{saving.Id}/close", new { type = "Maturity", date = "2026-06-01" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    // ---- 기간별 저금 합계 ----

    private record BankDto(string BankName, decimal Balance, decimal Limit, decimal Excess);

    private record SummaryDto(
        decimal Deposited, decimal Withdrawn, decimal Interest, decimal NetSaved, decimal TotalBalance, List<BankDto> ProtectionWarnings);

    [Fact]
    public async Task Summary_ExcludesOpeningAndCountsInterest()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, new { name = "여행 자금", kind = "Free", startDate = "2026-01-01", openingAmount = 200000 });
        await AddEntryAsync(client, saving.Id, new { date = "2026-03-01", type = "Deposit", amount = 50000 }, HttpStatusCode.Created);
        await AddEntryAsync(client, saving.Id, new { date = "2026-03-05", type = "Withdrawal", amount = 20000 }, HttpStatusCode.Created);
        await AddEntryAsync(client, saving.Id, new { date = "2026-03-31", type = "Interest", amount = 1000, recordAsIncome = false }, HttpStatusCode.Created);
        // 기간 밖 (4월)
        await AddEntryAsync(client, saving.Id, new { date = "2026-04-01", type = "Deposit", amount = 9999 }, HttpStatusCode.Created);

        var summary = (await client.GetFromJsonAsync<SummaryDto>("/api/savings/summary?from=2026-03-01&to=2026-03-31"))!;

        // 기존 금액 20만 원은 3월 저금이 아니다 (결정 D24). 3월 저금 = 50,000 + 1,000 − 20,000
        Assert.Equal(50000m, summary.Deposited);
        Assert.Equal(20000m, summary.Withdrawn);
        Assert.Equal(1000m, summary.Interest);
        Assert.Equal(31000m, summary.NetSaved);
        // 3월 31일까지의 현재 금액은 기존 금액 포함, 4월 입금 제외
        Assert.Equal(231000m, summary.TotalBalance);
        Assert.Empty(summary.ProtectionWarnings);
    }

    [Fact]
    public async Task Save_RejectsFutureStartAndMutualTaxForHousing()
    {
        var client = await _server.RegisterAndLoginAsync();

        // 가입일은 오늘까지만 (먼 미래 날짜로 확인해서 테스트 날짜에 영향받지 않게)
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/savings",
            new { name = "미래 저금", kind = "Free", startDate = "2099-01-01" }), "StartDate");

        // 수정으로 가입일을 미래로 바꾸는 것도 막는다
        var saving = await CreateSavingAsync(client, new { name = "비상금", kind = "Free", startDate = "2026-01-01" });
        await AssertFieldErrorAsync(await client.PutAsJsonAsync($"/api/savings/{saving.Id}",
            new { name = "비상금", kind = "Free", startDate = "2099-01-01" }), "StartDate");

        // 청약은 상호금융 저율과세를 고를 수 없다
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/savings",
            new { name = "테스트 청약", kind = "Housing", startDate = "2026-01-01", taxType = "MutualLowRate" }), "TaxType");
    }

    [Fact]
    public async Task Housing_NoMaturityNoWithdrawal_ExcludedFromProtection()
    {
        var client = await _server.RegisterAndLoginAsync();
        // 청약 (결정 D33): 만기일·연이율을 보내도 저장하지 않는다. 예금자보호 대상이 아니라 1억 원이 넘어도 안내하지 않는다
        var saving = await CreateSavingAsync(client, new
        {
            name = "테스트 청약", kind = "Housing", bankName = "테스트은행", startDate = "2024-01-10",
            maturityDate = "2030-01-10", interestRate = 9.9, plannedAmount = 100000, isYouthHousing = true,
            openingAmount = 150000000,
        });

        Assert.Equal("Housing", saving.Kind);
        Assert.Null(saving.MaturityDate);
        Assert.Null(saving.InterestRate);
        Assert.Null(saving.Calculation!.PlanDifference);

        // 출금은 막고 해지만
        var withdrawal = await client.PostAsJsonAsync($"/api/savings/{saving.Id}/entries",
            new { date = "2026-03-01", type = "Withdrawal", amount = 1000 });
        Assert.Equal(HttpStatusCode.BadRequest, withdrawal.StatusCode);

        var summary = (await client.GetFromJsonAsync<SummaryDto>("/api/savings/summary?from=2026-03-01&to=2026-03-31"))!;
        Assert.Empty(summary.ProtectionWarnings);
    }

    [Fact]
    public async Task Ledger_ShowsNetSavedAndBalanceAfterSaving()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, new { name = "여행 자금", kind = "Free", startDate = "2026-03-01", openingAmount = 200000 });
        await AddEntryAsync(client, saving.Id, new { date = "2026-03-01", type = "Deposit", amount = 50000 }, HttpStatusCode.Created);
        await AddEntryAsync(client, saving.Id, new { date = "2026-03-31", type = "Withdrawal", amount = 20000 }, HttpStatusCode.Created);
        // 이자는 가계부 수입으로도 기록된다 → 합계 +1,000, 저금 +1,000이라 남은 돈은 그대로
        await AddEntryAsync(client, saving.Id, new { date = "2026-03-31", type = "Interest", amount = 1000, recordAsIncome = true }, HttpStatusCode.Created);
        await AddEntryAsync(client, saving.Id, new { date = "2026-04-01", type = "Deposit", amount = 7000 }, HttpStatusCode.Created);

        // 3월: 합계 1,000, 저금 50,000 − 20,000 + 1,000 = 31,000 → 남은 돈 −30,000 (기존 금액 20만 원은 빠진다)
        var march = await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3");
        Assert.Equal(31000m, march.GetProperty("netSaved").GetDecimal());
        Assert.Equal(-30000m, march.GetProperty("balanceAfterSaving").GetDecimal());
        var summary = (await client.GetFromJsonAsync<SummaryDto>("/api/savings/summary?from=2026-03-01&to=2026-03-31"))!;
        Assert.Equal(summary.NetSaved, march.GetProperty("netSaved").GetDecimal());

        // 한 해: 4월 입금까지
        var year = await client.GetFromJsonAsync<JsonElement>("/api/transactions/yearly?year=2026");
        Assert.Equal(38000m, year.GetProperty("netSaved").GetDecimal());
        Assert.Equal(-37000m, year.GetProperty("balanceAfterSaving").GetDecimal());

        // 다른 사용자의 가계부에는 내 저금이 섞이지 않는다
        var other = await _server.RegisterAndLoginAsync();
        var othersMarch = await other.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3");
        Assert.Equal(0m, othersMarch.GetProperty("netSaved").GetDecimal());
    }

    [Fact]
    public async Task Summary_WarnsWhenBankTotalExceedsProtectionLimit()
    {
        var client = await _server.RegisterAndLoginAsync();
        // 같은 금융기관(가짜 이름)에 6천만 원 예금 2개 = 1억 2천만 원 → 한도 1억 원 초과
        foreach (var name in new[] { "예금 1", "예금 2" })
        {
            await CreateSavingAsync(client, new
            {
                name, kind = "Deposit", bankName = "테스트은행", startDate = "2026-01-01", maturityDate = "2027-01-01",
                interestRate = 3, openingAmount = 60000000,
            });
        }
        await CreateSavingAsync(client, new { name = "비상금", kind = "Free", bankName = "가짜은행", startDate = "2026-01-01", openingAmount = 500000 });

        var summary = (await client.GetFromJsonAsync<SummaryDto>("/api/savings/summary?from=2026-01-01&to=2026-12-31"))!;

        var warning = Assert.Single(summary.ProtectionWarnings);
        // 1억 2천만 원 − 한도 1억 원 = 2천만 원 초과
        Assert.Equal(new BankDto("테스트은행", 120000000m, 100000000m, 20000000m), warning);
    }

    [Fact]
    public async Task Summary_DoesNotWarnWhenBankTotalIsExactlyTheLimit()
    {
        var client = await _server.RegisterAndLoginAsync();
        await CreateSavingAsync(client, new { name = "딱 1억", kind = "Free", bankName = "테스트은행", startDate = "2026-01-01", openingAmount = 100000000 });

        var summary = (await client.GetFromJsonAsync<SummaryDto>("/api/savings/summary?from=2026-01-01&to=2026-12-31"))!;

        Assert.Empty(summary.ProtectionWarnings);
    }

    [Fact]
    public async Task Summary_RejectsReversedPeriod()
    {
        var client = await _server.RegisterAndLoginAsync();

        var response = await client.GetAsync("/api/savings/summary?from=2026-03-31&to=2026-03-01");

        await AssertFieldErrorAsync(response, "to");
    }

    // ---- 예상 이자를 계산할 수 없는 저금 ----

    // 월복리인데 기간이 아주 길고 이율이 아주 높으면, 이자가 decimal에 담을 수 있는 값(약 7.9 × 10²⁸)을 넘어 계산이 실패한다.
    // 날짜는 모두 받을 수 있는 범위(DateRules) 안이라 날짜 검사로는 걸러지지 않는다.
    // 목록은 모든 저금을 계산하므로, 이런 저금이 한 건이라도 저장되면 저금 화면이 통째로 500이 된다 → 저장하기 전에 거절해야 한다
    private static object Uncalculable(string kind = "Deposit", decimal? openingAmount = 10_000_000, decimal interestRate = 100) => new
    {
        name = "계산 안 되는 저금", kind, startDate = "2000-01-01", maturityDate = "2100-12-31",
        interestRate, interestMethod = "MonthlyCompound", paymentType = "Fixed", plannedAmount = 300000, openingAmount,
    };

    [Theory]
    [InlineData("Deposit")]
    [InlineData("Installment")]
    public async Task Create_WhenInterestCannotBeCalculated_SavesNothing(string kind)
    {
        var client = await _server.RegisterAndLoginAsync();

        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/savings", Uncalculable(kind)), "InterestRate");

        Assert.Empty((await client.GetFromJsonAsync<List<SavingDto>>("/api/savings"))!);
    }

    [Fact]
    public async Task Update_WhenInterestCannotBeCalculated_KeepsOldValues()
    {
        var client = await _server.RegisterAndLoginAsync();
        var saving = await CreateSavingAsync(client, Deposit(openingAmount: 10_000_000));

        await AssertFieldErrorAsync(await client.PutAsJsonAsync($"/api/savings/{saving.Id}", Uncalculable()), "InterestRate");

        Assert.Equal(saving, Assert.Single((await client.GetFromJsonAsync<List<SavingDto>>("/api/savings"))!));
    }

    // 원금을 아직 넣지 않은 예금은 계산할 것이 없어서 등록된다. 계산이 안 되는 것은 원금을 넣거나 늘릴 때다
    [Fact]
    public async Task Entry_WhenInterestCannotBeCalculated_IsNotSaved()
    {
        var client = await _server.RegisterAndLoginAsync();
        // 연 46.5%로 101년이면 약 10²⁰배가 된다: 1,000원은 계산되고 100억 원은 안 된다
        var saving = await CreateSavingAsync(client, Uncalculable(openingAmount: null, interestRate: 46.5m));
        object Principal(decimal amount) => new { date = "2000-01-01", type = "Deposit", amount };
        var entries = $"/api/savings/{saving.Id}/entries";

        await AssertFieldErrorAsync(await client.PostAsJsonAsync(entries, Principal(10_000_000_000)), "Amount");
        Assert.Empty((await DetailAsync(client, saving.Id)).Entries);

        var entry = await AddEntryAsync(client, saving.Id, Principal(1000), HttpStatusCode.Created);
        await AssertFieldErrorAsync(await client.PutAsJsonAsync($"{entries}/{entry!.Id}", Principal(10_000_000_000)), "Amount");
        Assert.Equal(1000m, Assert.Single((await DetailAsync(client, saving.Id)).Entries).Amount);
    }

    // ---- 테스트 도우미 ----

    private static async Task<SavingDto> CreateSavingAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/savings", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SavingDto>())!;
    }

    private static async Task<DetailDto> DetailAsync(HttpClient client, int id) =>
        (await client.GetFromJsonAsync<DetailDto>($"/api/savings/{id}"))!;

    // ---- 26주 계획표 ----

    [Fact]
    public async Task Detail_WeeklyPlan_OnlyForActiveWeeklySaving()
    {
        var client = await _server.RegisterAndLoginAsync();

        // 다른 종류(정액)는 계획표가 없다
        var fixedSaving = await CreateSavingAsync(client, Installment());
        Assert.Null((await DetailAsync(client, fixedSaving.Id)).WeeklyPlan);

        // 26주형: 기존 금액 3만 원 = 1주차(1만) + 2주차(2만)까지 채움
        var weekly = await CreateSavingAsync(client, new
        {
            name = "테스트 26주", kind = "Installment", startDate = "2026-01-01", maturityDate = "2026-07-02",
            interestRate = 4, paymentType = "WeeklyIncreasing", plannedAmount = 10000, openingAmount = 30000,
        });
        var plan = (await DetailAsync(client, weekly.Id)).WeeklyPlan;
        Assert.NotNull(plan);
        Assert.Equal(26, plan.Count);
        Assert.Equal(new WeekDto(2, "2026-01-08", 20000m, 30000m, "Paid"), plan[1]);
        Assert.NotEqual("Paid", plan[2].Status);

        // 중도해지하면(완료) 계획표를 보내지 않는다
        var closed = await client.PostAsJsonAsync($"/api/savings/{weekly.Id}/close", new { type = "Cancel", date = "2026-02-01" });
        closed.EnsureSuccessStatusCode();
        Assert.Null((await DetailAsync(client, weekly.Id)).WeeklyPlan);
    }

    // ---- 기존 금액 추정 ----

    private record EstimateDto(int Count, int TotalCount, decimal Amount);

    [Fact]
    public async Task EstimateOpening_WithCount_ReturnsPaidPrincipal()
    {
        var client = await _server.RegisterAndLoginAsync();

        var fixedResult = await client.GetFromJsonAsync<EstimateDto>(
            "/api/savings/opening-estimate?paymentType=Fixed&plannedAmount=300000&startDate=2026-01-01&maturityDate=2027-01-01&count=6");
        Assert.Equal(new EstimateDto(6, 12, 1_800_000m), fixedResult);

        // 26주형 첫 주 1만 원, 4주차까지 = 1 + 2 + 3 + 4 = 10만 원
        var weekly = await client.GetFromJsonAsync<EstimateDto>(
            "/api/savings/opening-estimate?paymentType=WeeklyIncreasing&plannedAmount=10000&startDate=2026-01-01&maturityDate=2026-07-02&count=4");
        Assert.Equal(new EstimateDto(4, 26, 100_000m), weekly);
    }

    [Fact]
    public async Task EstimateOpening_WithoutCount_UsesPaymentsDueUntilToday()
    {
        var client = await _server.RegisterAndLoginAsync();

        // 이미 만기가 지난 기간이라 "오늘까지 돌아온 회차" = 전체 12회 (실행 날짜와 상관없이 같은 결과)
        var result = await client.GetFromJsonAsync<EstimateDto>(
            "/api/savings/opening-estimate?paymentType=Fixed&plannedAmount=100000&startDate=2020-01-01&maturityDate=2021-01-01");
        Assert.Equal(new EstimateDto(12, 12, 1_200_000m), result);
    }

    [Theory]
    // 자유적립은 추정 불가, 회차가 전체보다 많음, 만기일이 가입일보다 앞, 금액 0, 필수 값 빠짐
    [InlineData("paymentType=Flexible&plannedAmount=300000&startDate=2026-01-01&maturityDate=2027-01-01", "PaymentType")]
    [InlineData("paymentType=Fixed&plannedAmount=300000&startDate=2026-01-01&maturityDate=2027-01-01&count=13", "Count")]
    [InlineData("paymentType=Fixed&plannedAmount=300000&startDate=2026-01-01&maturityDate=2025-01-01", "MaturityDate")]
    [InlineData("paymentType=Fixed&plannedAmount=0&startDate=2026-01-01&maturityDate=2027-01-01", "PlannedAmount")]
    [InlineData("paymentType=Fixed&startDate=2026-01-01&maturityDate=2027-01-01", "PlannedAmount")]
    public async Task EstimateOpening_RejectsInvalidInput(string query, string field)
    {
        var client = await _server.RegisterAndLoginAsync();
        await AssertFieldErrorAsync(await client.GetAsync($"/api/savings/opening-estimate?{query}"), field);
    }

    // 기록을 추가하고 상태 코드를 확인한다. 성공(201)이면 저장된 기록을 돌려준다
    private static async Task<EntryDto?> AddEntryAsync(HttpClient client, int savingId, object body, HttpStatusCode expected)
    {
        var response = await client.PostAsJsonAsync($"/api/savings/{savingId}/entries", body);
        Assert.Equal(expected, response.StatusCode);
        return expected == HttpStatusCode.Created ? await response.Content.ReadFromJsonAsync<EntryDto>() : null;
    }

    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _), $"errors에 {field}가 없습니다: {body}");
    }
}
