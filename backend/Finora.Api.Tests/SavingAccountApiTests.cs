using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Finora.Api.Tests;

// 저금 입금·출금에 계좌 연결 (결정 D35). 계좌 잔액, 총자산(두 번 세지 않음), 입력 검사, 계좌 삭제 409를 확인한다.
// 다른 사용자의 계좌를 고를 수 없는지는 UserIsolationTests에서 확인한다.
public class SavingAccountApiTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private readonly WebApplicationFactory<Program> _server =
        factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000"));

    private record AccountDto(int Id, string Name, decimal Balance);

    private record EntryDto(int Id, string Type, decimal Amount, int? AccountId, string? AccountName);

    private static object Entry(string type, decimal amount, int? accountId, string date = "2026-03-15") =>
        new { date, type, amount, accountId };

    [Fact]
    public async Task DepositAndWithdrawal_MoveMoneyBetweenAccountAndSaving()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000);
        var saving = await CreateFreeSavingAsync(client);

        // 입금: 통장에서 저금으로 30,000
        var created = await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Deposit", 30000, bank));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var deposit = (await created.Content.ReadFromJsonAsync<EntryDto>())!;
        Assert.Equal(new EntryDto(deposit.Id, "Deposit", 30000m, bank, "통장"), deposit);
        Assert.Equal(70000m, await BalanceAsync(client, bank));

        // 출금: 저금에서 통장으로 10,000
        var withdrawal = (await (await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Withdrawal", 10000, bank)))
            .Content.ReadFromJsonAsync<EntryDto>())!;
        Assert.Equal(80000m, await BalanceAsync(client, bank));

        // 금액 수정 → 다시 계산, 계좌 연결을 빼면 → 계좌에 영향 없음
        (await client.PutAsJsonAsync($"/api/savings/{saving}/entries/{deposit.Id}", Entry("Deposit", 50000, bank))).EnsureSuccessStatusCode();
        Assert.Equal(60000m, await BalanceAsync(client, bank));
        (await client.PutAsJsonAsync($"/api/savings/{saving}/entries/{withdrawal.Id}", Entry("Withdrawal", 10000, null))).EnsureSuccessStatusCode();
        Assert.Equal(50000m, await BalanceAsync(client, bank));

        // 삭제하면 원래대로
        (await client.DeleteAsync($"/api/savings/{saving}/entries/{deposit.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(100000m, await BalanceAsync(client, bank));
    }

    [Fact]
    public async Task Deposit_DoesNotChangeTotalAssetsOrLedger()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000);
        var saving = await CreateFreeSavingAsync(client);
        var before = await client.GetFromJsonAsync<JsonElement>("/api/accounts/summary");

        (await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Deposit", 30000, bank))).EnsureSuccessStatusCode();

        // 계좌에서 빠진 만큼 저금이 늘었다 → 총자산은 그대로 (두 번 세지 않는다)
        var after = await client.GetFromJsonAsync<JsonElement>("/api/accounts/summary");
        Assert.Equal(before.GetProperty("totalAssets").GetDecimal(), after.GetProperty("totalAssets").GetDecimal());
        Assert.Equal(70000m, after.GetProperty("accountTotal").GetDecimal());
        Assert.Equal(30000m, after.GetProperty("savingTotal").GetDecimal());

        // 가계부에는 여전히 지출로 잡히지 않는다 (결정 D24)
        var monthly = await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3");
        Assert.Equal((0m, 0m), (monthly.GetProperty("income").GetDecimal(), monthly.GetProperty("expense").GetDecimal()));
    }

    [Fact]
    public async Task Entry_CountsOnlyFromAccountOpeningDate()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000, "2026-03-10");
        var saving = await CreateFreeSavingAsync(client);

        // 기준일 전 입금은 이미 기준 금액에 반영돼 있다고 본다 (거래와 같은 규칙, 결정 D30)
        (await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Deposit", 20000, bank, "2026-03-05"))).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Deposit", 1000, bank, "2026-03-10"))).EnsureSuccessStatusCode();

        Assert.Equal(99000m, await BalanceAsync(client, bank));
    }

    [Fact]
    public async Task Entry_RejectsAccountOnInterestUnknownOrInactiveAccount()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000);
        var old = await CreateAccountAsync(client, "옛 통장", 0);
        var saving = await CreateFreeSavingAsync(client);

        // 이자에는 계좌를 연결하지 않는다 (저금 안에 쌓이는 돈)
        await AssertFieldErrorAsync(await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Interest", 500, bank)), "accountId");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Deposit", 500, int.MaxValue)), "accountId");

        // 옛 통장에 연결한 입금을 만든 뒤 옛 통장을 사용 안 함으로
        var linked = (await (await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Deposit", 1000, old)))
            .Content.ReadFromJsonAsync<EntryDto>())!;
        (await client.PutAsJsonAsync($"/api/accounts/{old}", new { name = "옛 통장", type = "Bank", openingBalance = 0, openingDate = "2026-01-01", isActive = false }))
            .EnsureSuccessStatusCode();

        // 사용 안 함 계좌는 새로 고를 수 없다
        await AssertFieldErrorAsync(await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Deposit", 500, old)), "accountId");
        // 이미 연결된 그대로 두는 수정은 된다
        (await client.PutAsJsonAsync($"/api/savings/{saving}/entries/{linked.Id}", Entry("Deposit", 2000, old))).EnsureSuccessStatusCode();
        Assert.Equal(-2000m, await BalanceAsync(client, old));
    }

    [Fact]
    public async Task Entry_AllowsBrokerageAccount()
    {
        var client = await _server.RegisterAndLoginAsync();
        var response = await client.PostAsJsonAsync("/api/accounts", new { name = "증권", type = "Brokerage", openingBalance = 50000, openingDate = "2026-01-01" });
        var brokerage = (await response.Content.ReadFromJsonAsync<AccountDto>())!.Id;
        var saving = await CreateFreeSavingAsync(client);

        (await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Deposit", 20000, brokerage))).EnsureSuccessStatusCode();

        Assert.Equal(30000m, await BalanceAsync(client, brokerage));
    }

    [Fact]
    public async Task DeleteAccount_LinkedToSavingEntry_Returns409()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000);
        var saving = await CreateFreeSavingAsync(client);
        var entry = (await (await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Deposit", 1000, bank)))
            .Content.ReadFromJsonAsync<EntryDto>())!;

        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/accounts/{bank}")).StatusCode);

        (await client.DeleteAsync($"/api/savings/{saving}/entries/{entry.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/accounts/{bank}")).StatusCode);
    }

    [Fact]
    public async Task Close_LinksWithdrawalToAccount_InterestStaysUnlinked()
    {
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000);
        var saving = await CreateDepositSavingAsync(client, 1000000);

        // 만기 수령: 원금 1,000,000 + 이자 10,000 → 출금 1,010,000이 통장으로 들어온다
        var response = await client.PostAsJsonAsync($"/api/savings/{saving}/close",
            new { type = "Maturity", date = "2026-06-01", interest = 10000, recordInterestAsIncome = false, accountId = bank });
        response.EnsureSuccessStatusCode();
        Assert.Equal(1110000m, await BalanceAsync(client, bank));

        var entries = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("entries").EnumerateArray()
            .Select(e => (Type: e.GetProperty("type").GetString(), AccountId: e.TryGetProperty("accountId", out var a) ? a.GetInt32() : (int?)null))
            .ToList();
        Assert.Contains(("Withdrawal", (int?)bank), entries);
        Assert.Contains(("Interest", (int?)null), entries);
    }

    [Fact]
    public async Task Close_RejectsUnknownOrInactiveAccount()
    {
        var client = await _server.RegisterAndLoginAsync();
        var old = await CreateAccountAsync(client, "옛 통장", 0);
        (await client.PutAsJsonAsync($"/api/accounts/{old}", new { name = "옛 통장", type = "Bank", openingBalance = 0, openingDate = "2026-01-01", isActive = false }))
            .EnsureSuccessStatusCode();
        var saving = await CreateDepositSavingAsync(client, 1000000);

        await AssertFieldErrorAsync(await client.PostAsJsonAsync($"/api/savings/{saving}/close",
            new { type = "Cancel", date = "2026-06-01", accountId = old }), "accountId");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync($"/api/savings/{saving}/close",
            new { type = "Cancel", date = "2026-06-01", accountId = int.MaxValue }), "accountId");

        // 거절됐으므로 저금은 그대로 진행 중
        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/savings/{saving}");
        Assert.Equal("Active", detail.GetProperty("saving").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Housing_DepositFromAccount_CloseReturnsMoneyToAccount()
    {
        // 청약(결정 D33) + 계좌(결정 D35): 통장에서 입금 → 해지하면 남은 돈 + 이자가 통장으로 돌아온다
        var client = await _server.RegisterAndLoginAsync();
        var bank = await CreateAccountAsync(client, "통장", 100000);
        var created = await client.PostAsJsonAsync("/api/savings", new { name = "테스트 청약", kind = "Housing", startDate = "2026-02-01" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var saving = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.Created,
            (await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Deposit", 50000, bank))).StatusCode);
        Assert.Equal(50000m, await BalanceAsync(client, bank));

        // 청약은 출금도, 중간 이자 기록도 없다 (이자는 해지할 때)
        await AssertFieldErrorAsync(await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Withdrawal", 10000, bank)), "type");
        await AssertFieldErrorAsync(await client.PostAsJsonAsync($"/api/savings/{saving}/entries", Entry("Interest", 100, null)), "type");

        // 해지: 출금 50,000(메모 "해지")이 통장으로, 이자 1,000은 저금 안의 이자 기록 → 통장 50,000 + 51,000
        var response = await client.PostAsJsonAsync($"/api/savings/{saving}/close",
            new { type = "Cancel", date = "2026-06-01", interest = 1000, recordInterestAsIncome = false, accountId = bank });
        response.EnsureSuccessStatusCode();
        Assert.Equal(101000m, await BalanceAsync(client, bank));

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var savingJson = body.GetProperty("saving");
        Assert.Equal("Completed", savingJson.GetProperty("status").GetString());
        // 해지한 청약은 "오늘 해지하면" 예상 값을 보여주지 않는다 (null이면 응답에서 빠진다)
        Assert.False(savingJson.GetProperty("calculation").TryGetProperty("expectedReceive", out var receive)
            && receive.ValueKind != JsonValueKind.Null);
        Assert.Contains(body.GetProperty("entries").EnumerateArray(), e =>
            e.GetProperty("type").GetString() == "Withdrawal" && e.GetProperty("memo").GetString() == "해지"
            && e.GetProperty("accountId").GetInt32() == bank);
    }

    // ---- 테스트 도우미 ----

    // 원금(기존 금액)이 들어 있는 예금 (가짜 데이터)
    private static async Task<int> CreateDepositSavingAsync(HttpClient client, decimal openingAmount)
    {
        var response = await client.PostAsJsonAsync("/api/savings", new
        {
            name = "테스트 예금", kind = "Deposit", startDate = "2026-02-01", maturityDate = "2027-02-01", interestRate = 3.2, openingAmount,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static async Task<int> CreateAccountAsync(HttpClient client, string name, decimal openingBalance, string openingDate = "2026-01-01")
    {
        var response = await client.PostAsJsonAsync("/api/accounts", new { name, type = "Bank", openingBalance, openingDate });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountDto>())!.Id;
    }

    private static async Task<int> CreateFreeSavingAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/savings", new { name = "비상금", kind = "Free", startDate = "2026-01-01" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static async Task<decimal> BalanceAsync(HttpClient client, int accountId) =>
        (await client.GetFromJsonAsync<List<AccountDto>>("/api/accounts"))!.Single(a => a.Id == accountId).Balance;

    // 오류의 키는 요청 속성 이름이다. 대소문자는 구분하지 않고 찾는다 (TransferApiTests와 같다)
    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(body.GetProperty("errors").EnumerateObject(), e => e.Name.Equals(field, StringComparison.OrdinalIgnoreCase));
    }
}
