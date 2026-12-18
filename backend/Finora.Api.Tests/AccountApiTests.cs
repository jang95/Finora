using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Finora.Api.Tests;

// 계좌 등록·수정·삭제 (결정 D30). 다른 사용자 데이터 접근은 UserIsolationTests에서 확인한다.
public class AccountApiTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private readonly WebApplicationFactory<Program> _server =
        factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000"));

    private record AccountDto(int Id, string Name, string Type, decimal OpeningBalance, string OpeningDate, bool IsActive, decimal Balance);

    private static object Body(
        string name = "생활비 통장", string type = "Bank", decimal openingBalance = 1500000, string openingDate = "2026-01-01", bool? isActive = null) =>
        new { name, type, openingBalance, openingDate, isActive };

    [Fact]
    public async Task Create_ReturnsAccountWithOpeningBalanceAsBalance()
    {
        var client = await _server.RegisterAndLoginAsync();

        // 이름 앞뒤 공백은 지운다
        var created = await CreateAsync(client, Body(name: " 생활비 통장 "));

        Assert.Equal(created with { Name = "생활비 통장", Type = "Bank", OpeningBalance = 1500000m, OpeningDate = "2026-01-01", IsActive = true, Balance = 1500000m }, created);
        Assert.Equal(created, Assert.Single(await ListAsync(client)));
    }

    [Fact]
    public async Task Create_AllowsNegativeOpeningBalance()
    {
        var client = await _server.RegisterAndLoginAsync();

        Assert.Equal(-300000m, (await CreateAsync(client, Body(name: "마이너스 통장", openingBalance: -300000))).Balance);
    }

    [Fact]
    public async Task Update_ChangesValuesAndKeepsActiveWhenOmitted()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body())).Id;

        // 사용 안 함으로 바꾼 뒤, isActive 없이 이름만 바꿔도 다시 켜지지 않는다
        (await client.PutAsJsonAsync($"/api/accounts/{id}", Body(isActive: false))).EnsureSuccessStatusCode();
        var response = await client.PutAsJsonAsync($"/api/accounts/{id}", Body(name: "옛 통장", openingBalance: 1000));

        var updated = (await response.Content.ReadFromJsonAsync<AccountDto>())!;
        Assert.Equal("옛 통장", updated.Name);
        Assert.Equal(1000m, updated.Balance);
        Assert.False(updated.IsActive);
    }

    [Fact]
    public async Task GetAll_ReturnsActiveAccountsFirst()
    {
        var client = await _server.RegisterAndLoginAsync();
        var first = await CreateAsync(client, Body(name: "안 쓰는 통장"));
        await CreateAsync(client, Body(name: "지갑", type: "Cash"));
        (await client.PutAsJsonAsync($"/api/accounts/{first.Id}", Body(name: "안 쓰는 통장", isActive: false))).EnsureSuccessStatusCode();

        Assert.Equal(["지갑", "안 쓰는 통장"], (await ListAsync(client)).Select(a => a.Name));
    }

    [Fact]
    public async Task Delete_RemovesAccount()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body())).Id;

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/accounts/{id}")).StatusCode);
        Assert.Empty(await ListAsync(client));
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/accounts/{id}")).StatusCode);
    }

    [Fact]
    public async Task Save_RejectsDuplicateNameButAllowsKeepingOwnName()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body(name: "지갑"))).Id;
        await CreateAsync(client, Body(name: "통장"));

        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/accounts", Body(name: "지갑")), "name");
        await AssertFieldErrorAsync(await client.PutAsJsonAsync($"/api/accounts/{id}", Body(name: "통장")), "name");
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/accounts/{id}", Body(name: "지갑"))).StatusCode);
    }

    [Fact]
    public async Task Create_RejectsInvalidInput()
    {
        var client = await _server.RegisterAndLoginAsync();

        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/accounts", Body(name: "  ")), "name");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/accounts", Body(openingBalance: 0.001m)), "openingBalance");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/accounts", Body(openingDate: "2999-01-01")), "openingDate");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/accounts", new { name = "통장", openingBalance = 0, openingDate = "2026-01-01" }), "type");
        // 예금·적금은 계좌 종류가 아니다 (저금에서 관리). 없는 enum 값은 JSON을 읽다가 400
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/accounts", Body(type: "Savings"))).StatusCode);
    }

    private record SummaryDto(decimal AccountTotal, decimal SavingTotal, decimal StockTotal, decimal TotalAssets);

    [Fact]
    public async Task Summary_AddsAccountsAndSavings()
    {
        var client = await _server.RegisterAndLoginAsync();
        // 아무것도 없으면 모두 0
        Assert.Equal(new SummaryDto(0, 0, 0, 0), await client.GetFromJsonAsync<SummaryDto>("/api/accounts/summary"));

        await CreateAsync(client, Body(name: "통장", openingBalance: 1000000));
        await CreateAsync(client, Body(name: "마이너스 통장", openingBalance: -300000));
        // 사용 안 함 계좌에 남은 돈도 총자산에 들어간다
        var old = await CreateAsync(client, Body(name: "옛 통장", openingBalance: 50000));
        (await client.PutAsJsonAsync($"/api/accounts/{old.Id}", Body(name: "옛 통장", openingBalance: 50000, isActive: false))).EnsureSuccessStatusCode();

        var saving = await client.PostAsJsonAsync("/api/savings", new { name = "비상금", kind = "Free", startDate = "2026-01-01", openingAmount = 200000 });
        var savingId = (await saving.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        (await client.PostAsJsonAsync($"/api/savings/{savingId}/entries", new { date = "2026-01-02", type = "Withdrawal", amount = 30000 })).EnsureSuccessStatusCode();

        Assert.Equal(new SummaryDto(750000, 170000, 0, 920000), await client.GetFromJsonAsync<SummaryDto>("/api/accounts/summary"));
    }

    // ---- 거래 연결과 잔액 (Phase 8 완료 기준: "거래를 등록·수정·삭제하면 계좌 잔액이 맞게 바뀜") ----

    private record TransactionDto(int Id, decimal Amount, int? AccountId, string? AccountName);

    [Fact]
    public async Task Balance_FollowsTransactionCreateUpdateDelete()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = (await CreateAsync(client, Body(name: "통장", openingBalance: 100000))).Id;
        var wallet = (await CreateAsync(client, Body(name: "지갑", type: "Cash", openingBalance: 5000))).Id;

        await AddTransactionAsync(client, "Income", 30000.5m, bank);
        var expense = await AddTransactionAsync(client, "Expense", 12000, bank);
        Assert.Equal("통장", expense.AccountName);
        Assert.Equal((118000.5m, 5000m), await BalancesAsync(client, bank, wallet));

        // 금액과 계좌를 바꾸면 옛 계좌에서는 빠지고 새 계좌에 반영된다
        (await client.PutAsJsonAsync($"/api/transactions/{expense.Id}", await TransactionBodyAsync(client, "Expense", 2000, wallet))).EnsureSuccessStatusCode();
        Assert.Equal((130000.5m, 3000m), await BalancesAsync(client, bank, wallet));

        // 계좌를 비우면 어느 계좌에도 반영되지 않는다
        (await client.PutAsJsonAsync($"/api/transactions/{expense.Id}", await TransactionBodyAsync(client, "Expense", 2000, null))).EnsureSuccessStatusCode();
        Assert.Equal((130000.5m, 5000m), await BalancesAsync(client, bank, wallet));

        var another = await AddTransactionAsync(client, "Expense", 1000, bank);
        Assert.Equal((129000.5m, 5000m), await BalancesAsync(client, bank, wallet));
        (await client.DeleteAsync($"/api/transactions/{another.Id}")).EnsureSuccessStatusCode();
        Assert.Equal((130000.5m, 5000m), await BalancesAsync(client, bank, wallet));

        // 총자산의 계좌 합계도 같은 잔액을 쓴다
        Assert.Equal(135000.5m, (await client.GetFromJsonAsync<SummaryDto>("/api/accounts/summary"))!.AccountTotal);
    }

    [Fact]
    public async Task Balance_CountsOnlyFromOpeningDateToToday()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body(openingBalance: 100000, openingDate: "2026-03-10"))).Id;

        await AddTransactionAsync(client, "Expense", 1, id, "2026-03-09"); // 기준일 전날: 빠짐
        await AddTransactionAsync(client, "Expense", 20, id, "2026-03-10"); // 기준일 당일: 포함
        // 한국 날짜와 하루 차이가 나도 미래가 되도록 3일 뒤
        await AddTransactionAsync(client, "Expense", 300, id, DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd"));

        Assert.Equal(99980m, Assert.Single(await ListAsync(client)).Balance);
    }

    [Fact]
    public async Task Delete_WithTransactions_Returns409()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body())).Id;
        var transaction = await AddTransactionAsync(client, "Expense", 1000, id);

        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/accounts/{id}")).StatusCode);

        (await client.DeleteAsync($"/api/transactions/{transaction.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/accounts/{id}")).StatusCode);
    }

    [Fact]
    public async Task Transaction_CannotUseInactiveAccountButKeepsExistingLink()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = (await CreateAsync(client, Body(openingBalance: 10000))).Id;
        var linked = await AddTransactionAsync(client, "Expense", 1000, id);
        (await client.PutAsJsonAsync($"/api/accounts/{id}", Body(openingBalance: 10000, isActive: false))).EnsureSuccessStatusCode();

        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/transactions", await TransactionBodyAsync(client, "Expense", 1, id)), "accountId");
        // 이미 연결된 거래는 계좌를 그대로 두고 금액을 고칠 수 있다
        (await client.PutAsJsonAsync($"/api/transactions/{linked.Id}", await TransactionBodyAsync(client, "Expense", 4000, id))).EnsureSuccessStatusCode();
        Assert.Equal(6000m, Assert.Single(await ListAsync(client)).Balance);
    }

    [Fact]
    public async Task Transaction_SavingInterestCannotBeLinked()
    {
        var client = await _server.RegisterAndLoginAsync();
        var accountId = (await CreateAsync(client, Body())).Id;
        var saving = await client.PostAsJsonAsync("/api/savings", new { name = "비상금", kind = "Free", startDate = "2026-01-01", openingAmount = 100000 });
        var savingId = (await saving.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        (await client.PostAsJsonAsync($"/api/savings/{savingId}/entries", new { date = "2026-03-15", type = "Interest", amount = 500 })).EnsureSuccessStatusCode();
        var ledger = await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3");
        var interestId = ledger.GetProperty("days")[0].GetProperty("transactions")[0].GetProperty("id").GetInt32();

        var response = await client.PutAsJsonAsync($"/api/transactions/{interestId}", await TransactionBodyAsync(client, "Income", 500, accountId, "2026-03-15"));

        await AssertFieldErrorAsync(response, "accountId");
    }

    private static async Task<object> TransactionBodyAsync(HttpClient client, string type, decimal amount, int? accountId, string date = "2026-03-15")
    {
        var categories = await client.GetFromJsonAsync<JsonElement>("/api/categories");
        var categoryId = categories.EnumerateArray().First(c => c.GetProperty("type").GetString() == type).GetProperty("id").GetInt32();
        return new { date, type, categoryId, amount, accountId };
    }

    private static async Task<TransactionDto> AddTransactionAsync(HttpClient client, string type, decimal amount, int? accountId, string date = "2026-03-15")
    {
        var response = await client.PostAsJsonAsync("/api/transactions", await TransactionBodyAsync(client, type, amount, accountId, date));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TransactionDto>())!;
    }

    // 두 계좌의 잔액을 튜플로. 튜플은 값으로 비교되어 Assert.Equal 한 번에 확인할 수 있다
    private static async Task<(decimal, decimal)> BalancesAsync(HttpClient client, int first, int second)
    {
        var accounts = await ListAsync(client);
        return (accounts.Single(a => a.Id == first).Balance, accounts.Single(a => a.Id == second).Balance);
    }

    private static async Task<AccountDto> CreateAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/accounts", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountDto>())!;
    }

    private static async Task<List<AccountDto>> ListAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<AccountDto>>("/api/accounts"))!;

    // 오류의 키는 요청 속성 이름이다. 대소문자는 구분하지 않고 찾는다
    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(body.GetProperty("errors").EnumerateObject(), e => e.Name.Equals(field, StringComparison.OrdinalIgnoreCase));
    }
}
