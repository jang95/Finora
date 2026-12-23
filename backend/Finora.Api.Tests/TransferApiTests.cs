using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Finora.Api.Tests;

// 이체 = 내 계좌 간 이동 (결정 D34). 두 계좌 잔액, 입력 검사, 가계부·통계 합계에서 빠지는지 확인한다.
// 다른 사용자의 계좌로 이체할 수 없는지는 UserIsolationTests에서 확인한다.
public class TransferApiTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private readonly WebApplicationFactory<Program> _server =
        factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000"));

    private record AccountDto(int Id, string Name, decimal Balance);

    private record TransactionDto(int Id, string Type, int? CategoryId, decimal Amount, int? AccountId, string? AccountName, int? ToAccountId, string? ToAccountName);

    private static object Transfer(int? from, int? to, decimal amount = 30000, string date = "2026-03-15", int? categoryId = null) =>
        new { date, type = "Transfer", amount, accountId = from, toAccountId = to, categoryId };

    [Fact]
    public async Task Transfer_MovesMoneyBetweenAccounts_OnCreateUpdateDelete()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000);
        var wallet = await CreateAccountAsync(client, "지갑", 5000);

        var created = await client.PostAsJsonAsync("/api/transactions", Transfer(bank, wallet));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var transfer = (await created.Content.ReadFromJsonAsync<TransactionDto>())!;
        Assert.Equal(new TransactionDto(transfer.Id, "Transfer", null, 30000m, bank, "통장", wallet, "지갑"), transfer);
        Assert.Equal((70000m, 35000m), await BalancesAsync(client, bank, wallet));

        // 금액과 방향을 바꾸면 두 계좌 모두 다시 계산된다
        (await client.PutAsJsonAsync($"/api/transactions/{transfer.Id}", Transfer(wallet, bank, 10000))).EnsureSuccessStatusCode();
        Assert.Equal((110000m, -5000m), await BalancesAsync(client, bank, wallet));

        // 총자산은 이체로 바뀌지 않는다 (내 돈이 자리만 옮겼다)
        Assert.Equal(105000m, (await client.GetFromJsonAsync<JsonElement>("/api/accounts/summary")).GetProperty("accountTotal").GetDecimal());

        (await client.DeleteAsync($"/api/transactions/{transfer.Id}")).EnsureSuccessStatusCode();
        Assert.Equal((100000m, 5000m), await BalancesAsync(client, bank, wallet));
    }

    [Fact]
    public async Task Transfer_CountsEachAccountFromItsOwnOpeningDate()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000, "2026-03-01");
        var wallet = await CreateAccountAsync(client, "지갑", 0, "2026-03-10");

        // 3/5 이체: 보내는 통장은 기준일 뒤라 빠지고, 받는 지갑은 기준일 전이라 이미 기준 금액에 들어 있다고 본다
        (await client.PostAsJsonAsync("/api/transactions", Transfer(bank, wallet, 20000, "2026-03-05"))).EnsureSuccessStatusCode();
        // 3/10 이체: 두 계좌 모두 반영
        (await client.PostAsJsonAsync("/api/transactions", Transfer(bank, wallet, 1000, "2026-03-10"))).EnsureSuccessStatusCode();

        Assert.Equal((79000m, 1000m), await BalancesAsync(client, bank, wallet));
    }

    [Fact]
    public async Task Transfer_RejectsInvalidInput()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000);
        var wallet = await CreateAccountAsync(client, "지갑", 0);
        var categories = await client.GetFromJsonAsync<JsonElement>("/api/categories");
        var food = categories.EnumerateArray().First(c => c.GetProperty("name").GetString() == "식비").GetProperty("id").GetInt32();

        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/transactions", Transfer(bank, bank)), "toAccountId");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/transactions", Transfer(bank, null)), "toAccountId");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/transactions", Transfer(null, wallet)), "accountId");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/transactions", Transfer(bank, int.MaxValue)), "toAccountId");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/transactions", Transfer(bank, wallet, categoryId: food)), "categoryId");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/transactions", Transfer(bank, wallet, 0)), "amount");
        // 수입·지출에는 받는 계좌가 없다
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/transactions",
            new { date = "2026-03-15", type = "Expense", categoryId = food, amount = 1000, accountId = bank, toAccountId = wallet }), "toAccountId");

        Assert.Equal((100000m, 0m), await BalancesAsync(client, bank, wallet));
    }

    [Fact]
    public async Task Transfer_CannotUseInactiveAccountButKeepsExistingLink()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000);
        var wallet = await CreateAccountAsync(client, "지갑", 0);
        var response = await client.PostAsJsonAsync("/api/transactions", Transfer(bank, wallet, 1000));
        var transferId = (await response.Content.ReadFromJsonAsync<TransactionDto>())!.Id;
        (await client.PutAsJsonAsync($"/api/accounts/{wallet}",
            new { name = "지갑", type = "Cash", openingBalance = 0, openingDate = "2026-01-01", isActive = false })).EnsureSuccessStatusCode();

        // 사용 안 함 계좌로 새 이체는 안 된다
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/transactions", Transfer(bank, wallet)), "toAccountId");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync("/api/transactions", Transfer(wallet, bank)), "accountId");
        // 이미 연결된 이체는 금액을 고칠 수 있다
        (await client.PutAsJsonAsync($"/api/transactions/{transferId}", Transfer(bank, wallet, 4000))).EnsureSuccessStatusCode();
        Assert.Equal((96000m, 4000m), await BalancesAsync(client, bank, wallet));
        // 이체 안에서 방향을 바꾸는 것도 된다 (두 계좌 모두 이미 이 거래에 연결돼 있다)
        (await client.PutAsJsonAsync($"/api/transactions/{transferId}", Transfer(wallet, bank, 4000))).EnsureSuccessStatusCode();
        // 다시 통장 → 지갑으로 돌려 둔다 (지갑 = 받는 계좌)
        (await client.PutAsJsonAsync($"/api/transactions/{transferId}", Transfer(bank, wallet, 4000))).EnsureSuccessStatusCode();
        var categories = await client.GetFromJsonAsync<JsonElement>("/api/categories");
        var food = categories.EnumerateArray().First(c => c.GetProperty("name").GetString() == "식비").GetProperty("id").GetInt32();
        // 지출로 바꾸면서 사용 안 함인 옛 받는 계좌(지갑)를 새로 고를 수는 없다
        await AssertFieldErrorAsync(await client.PutAsJsonAsync($"/api/transactions/{transferId}",
            new { date = "2026-03-15", type = "Expense", categoryId = food, accountId = wallet, amount = 4000 }), "accountId");
    }

    [Fact]
    public async Task Transfer_IsExcludedFromLedgerAndStatisticsTotals()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 0);
        var wallet = await CreateAccountAsync(client, "지갑", 0);
        var categories = await client.GetFromJsonAsync<JsonElement>("/api/categories");
        int CategoryId(string name) => categories.EnumerateArray().First(c => c.GetProperty("name").GetString() == name).GetProperty("id").GetInt32();
        (await client.PostAsJsonAsync("/api/transactions", new { date = "2026-03-15", type = "Income", categoryId = CategoryId("급여"), amount = 1000 })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/transactions", new { date = "2026-03-15", type = "Expense", categoryId = CategoryId("식비"), amount = 300 })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/transactions", Transfer(bank, wallet, 50000))).EnsureSuccessStatusCode();

        // 가계부 월별: 이체는 목록에는 보이지만 합계(일별·월별)에는 없다
        var monthly = await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3");
        Assert.Equal((1000m, 300m, 700m), (monthly.GetProperty("income").GetDecimal(), monthly.GetProperty("expense").GetDecimal(), monthly.GetProperty("balance").GetDecimal()));
        var day = monthly.GetProperty("days")[0];
        Assert.Equal(3, day.GetProperty("transactions").GetArrayLength());
        Assert.Equal((1000m, 300m), (day.GetProperty("income").GetDecimal(), day.GetProperty("expense").GetDecimal()));

        var yearly = await client.GetFromJsonAsync<JsonElement>("/api/transactions/yearly?year=2026");
        Assert.Equal((1000m, 300m), (yearly.GetProperty("income").GetDecimal(), yearly.GetProperty("expense").GetDecimal()));

        // 통계: 기간 요약과 가계부 기준 총자산(D17), 월별, 일별
        var summary = await client.GetFromJsonAsync<JsonElement>("/api/statistics/summary?from=2026-03-01&to=2026-03-31");
        Assert.Equal((1000m, 300m, 700m), (summary.GetProperty("income").GetDecimal(), summary.GetProperty("expense").GetDecimal(), summary.GetProperty("totalAssets").GetDecimal()));
        var month = (await client.GetFromJsonAsync<JsonElement>("/api/statistics/monthly?from=2026-03-01&to=2026-03-31"))[0];
        Assert.Equal((1000m, 300m, 700m), (month.GetProperty("income").GetDecimal(), month.GetProperty("expense").GetDecimal(), month.GetProperty("totalAssets").GetDecimal()));
        var daily = (await client.GetFromJsonAsync<JsonElement>("/api/statistics/daily?from=2026-03-15&to=2026-03-15"))[0];
        Assert.Equal((1000m, 300m), (daily.GetProperty("income").GetDecimal(), daily.GetProperty("expense").GetDecimal()));
        // 카테고리별 지출·큰 지출 목록에도 이체는 없다
        Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/statistics/top-expenses?from=2026-03-01&to=2026-03-31&count=10")).EnumerateArray());
        Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/statistics/categories?from=2026-03-01&to=2026-03-31")).EnumerateArray());
    }

    [Fact]
    public async Task DeleteAccount_UsedAsTransferDestination_Returns409()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000);
        var wallet = await CreateAccountAsync(client, "지갑", 0);
        var response = await client.PostAsJsonAsync("/api/transactions", Transfer(bank, wallet, 1000));
        var transferId = (await response.Content.ReadFromJsonAsync<TransactionDto>())!.Id;

        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/accounts/{wallet}")).StatusCode);

        (await client.DeleteAsync($"/api/transactions/{transferId}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/accounts/{wallet}")).StatusCode);
    }

    [Fact]
    public async Task Transfer_SavingInterestCannotBecomeTransfer()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000);
        var wallet = await CreateAccountAsync(client, "지갑", 0);
        var saving = await client.PostAsJsonAsync("/api/savings", new { name = "비상금", kind = "Free", startDate = "2026-01-01", openingAmount = 100000 });
        var savingId = (await saving.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        (await client.PostAsJsonAsync($"/api/savings/{savingId}/entries", new { date = "2026-03-15", type = "Interest", amount = 500 })).EnsureSuccessStatusCode();
        var ledger = await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3");
        var interestId = ledger.GetProperty("days")[0].GetProperty("transactions")[0].GetProperty("id").GetInt32();

        await AssertFieldErrorAsync(await client.PutAsJsonAsync($"/api/transactions/{interestId}", Transfer(bank, wallet, 500)), "type");
    }

    // ---- 테스트 도우미 ----

    private static async Task<int> CreateAccountAsync(HttpClient client, string name, decimal openingBalance, string openingDate = "2026-01-01")
    {
        var response = await client.PostAsJsonAsync("/api/accounts", new { name, type = "Bank", openingBalance, openingDate });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountDto>())!.Id;
    }

    // 두 계좌의 잔액을 튜플로 (AccountApiTests.BalancesAsync와 같다)
    private static async Task<(decimal, decimal)> BalancesAsync(HttpClient client, int first, int second)
    {
        var accounts = (await client.GetFromJsonAsync<List<AccountDto>>("/api/accounts"))!;
        return (accounts.Single(a => a.Id == first).Balance, accounts.Single(a => a.Id == second).Balance);
    }

    // 오류의 키는 요청 속성 이름이다. 대소문자는 구분하지 않고 찾는다
    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(body.GetProperty("errors").EnumerateObject(), e => e.Name.Equals(field, StringComparison.OrdinalIgnoreCase));
    }
}
