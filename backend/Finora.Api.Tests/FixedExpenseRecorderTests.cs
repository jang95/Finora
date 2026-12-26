using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Finora.Api.Data.Entities;
using Finora.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Finora.Api.Tests;

// 고정 지출 자동 기록 (결정 D40). 시계를 옮긴 뒤 작업자의 RunOnceAsync를 직접 불러 확인한다.
// 시계를 두 주 넘게 옮기면 로그인 Cookie가 만료되므로, 그런 테스트는 결과를 API 대신 DB에서 읽는다
public class FixedExpenseRecorderTests : IClassFixture<PostgresApiFactory>
{
    // 시작 시각: 한국 2026-12-10 12:00
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 10, 3, 0, 0, TimeSpan.Zero));
    private readonly WebApplicationFactory<Program> _server;

    public FixedExpenseRecorderTests(PostgresApiFactory factory)
    {
        _server = factory.WithWebHostBuilder(b => b
            .UseSetting("Auth:LoginPermitPerMinute", "1000")
            .ConfigureTestServices(services => services.AddSingleton<TimeProvider>(_clock)));
    }

    [Fact]
    public async Task Records_ExpenseOnPaymentDay_OnlyOnce()
    {
        var client = await _server.RegisterAndLoginAsync();
        var account = await PostAsync(client, "/api/accounts", new { name = "통장", type = "Bank", openingBalance = 100000, openingDate = "2026-01-01" });
        var id = await CreateAsync(client, paymentDay: 12, accountId: account);

        // 결제일 전에는 적지 않는다
        await RunAsync();
        Assert.Empty(await TransactionsAsync(id));

        // 한국 시간으로 12일이 된 직후 (UTC로는 아직 11일)
        _clock.UtcNow = new DateTimeOffset(2026, 12, 11, 15, 0, 0, TimeSpan.Zero);
        await RunAsync();
        await RunAsync(); // 다시 확인해도 한 번만

        var transaction = Assert.Single(await TransactionsAsync(id));
        Assert.Equal(new DateOnly(2026, 12, 12), transaction.Date);
        Assert.Equal(TransactionType.Expense, transaction.Type);
        Assert.Equal(17000m, transaction.Amount);
        Assert.Equal("넷플릭스", transaction.Memo);

        // 가계부 합계·거래 응답·계좌 잔액·다음 결제 날짜에 모두 반영된다
        var ledger = await client.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=12");
        Assert.Equal(17000m, ledger.GetProperty("expense").GetDecimal());
        Assert.Equal(id, ledger.GetProperty("days")[0].GetProperty("transactions")[0].GetProperty("fixedExpenseId").GetInt32());
        Assert.Equal(83000m, (await client.GetFromJsonAsync<JsonElement>("/api/accounts"))[0].GetProperty("balance").GetDecimal());
        Assert.Equal("2027-01-12", (await client.GetFromJsonAsync<JsonElement>("/api/fixed-expenses")).GetProperty("items")[0].GetProperty("nextDate").GetString());
    }

    [Fact]
    public async Task CatchesUpMissedMonths_WithOriginalDates()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = await CreateAsync(client, paymentDay: 31);

        // 서버가 석 달 꺼져 있었다
        _clock.UtcNow = new DateTimeOffset(2027, 3, 5, 3, 0, 0, TimeSpan.Zero);
        await RunAsync();

        // 2월은 말일로 적고, 3월은 다시 31일로 돌아온다
        Assert.Equal(
            [new DateOnly(2026, 12, 31), new DateOnly(2027, 1, 31), new DateOnly(2027, 2, 28)],
            (await TransactionsAsync(id)).Select(t => t.Date));
        var fixedExpense = await FindAsync(id);
        Assert.Equal(new DateOnly(2027, 3, 31), fixedExpense.NextDate);
        Assert.Equal(new DateOnly(2027, 2, 28), fixedExpense.LastRecordedDate);
    }

    // 휴일이면 다음 영업일에, 그날 날짜로 적는다 (결정 D41)
    [Fact]
    public async Task MoveToBusinessDay_WaitsUntilNextBusinessDay()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = await PostAsync(client, "/api/fixed-expenses",
            new { name = "통신비", amount = 55000, paymentDay = 12, categoryId = await CategoryIdAsync(client), moveToBusinessDay = true });

        // 12월 12일(토)·13일(일)에는 적지 않는다
        _clock.UtcNow = new DateTimeOffset(2026, 12, 13, 3, 0, 0, TimeSpan.Zero);
        await RunAsync();
        Assert.Empty(await TransactionsAsync(id));

        _clock.UtcNow = new DateTimeOffset(2026, 12, 14, 3, 0, 0, TimeSpan.Zero);
        await RunAsync();
        Assert.Equal(new DateOnly(2026, 12, 14), Assert.Single(await TransactionsAsync(id)).Date);
        var fixedExpense = await FindAsync(id);
        Assert.Equal(new DateOnly(2026, 12, 12), fixedExpense.LastRecordedDate);
        Assert.Equal(new DateOnly(2027, 1, 12), fixedExpense.NextDate);
    }

    [Fact]
    public async Task DeletedTransaction_IsNotRecreated()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = await CreateAsync(client, paymentDay: 10);
        await RunAsync();
        var transaction = Assert.Single(await TransactionsAsync(id));

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/transactions/{transaction.Id}")).StatusCode);
        await RunAsync();

        Assert.Empty(await TransactionsAsync(id));
    }

    [Fact]
    public async Task PausedItem_IsNotRecorded()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = await CreateAsync(client, paymentDay: 10, isActive: false);

        await RunAsync();

        Assert.Empty(await TransactionsAsync(id));
    }

    [Fact]
    public async Task AmountChangeAndDelete_KeepPastTransactions()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = await CreateAsync(client, paymentDay: 10);
        await RunAsync();
        var transactionId = Assert.Single(await TransactionsAsync(id)).Id;

        var category = await CategoryIdAsync(client);
        (await client.PutAsJsonAsync($"/api/fixed-expenses/{id}", new { name = "넷플릭스", amount = 20000, paymentDay = 10, categoryId = category })).EnsureSuccessStatusCode();
        Assert.Equal(17000m, Assert.Single(await TransactionsAsync(id)).Amount);

        // 고정 지출을 지워도 거래는 남고 연결만 끊긴다
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/fixed-expenses/{id}")).StatusCode);
        await using var db = _server.CreateDb();
        var transaction = await db.Transactions.IgnoreQueryFilters().SingleAsync(t => t.Id == transactionId);
        Assert.Null(transaction.FixedExpenseId);
        Assert.Equal(17000m, transaction.Amount);
    }

    // 밀린 결제가 있을 때 수정하면, 지난 결제는 바꾸기 전 값으로 적힌다 (금액·결제일·일시정지 모두)
    [Fact]
    public async Task Update_RecordsOverduePaymentWithOldValuesFirst()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = await CreateAsync(client, paymentDay: 10);

        // 11일: 작업자가 돌기 전에 사용자가 금액·결제일을 바꾸고 일시정지한다
        _clock.UtcNow = new DateTimeOffset(2026, 12, 11, 3, 0, 0, TimeSpan.Zero);
        var body = new { name = "새 이름", amount = 20000, paymentDay = 15, categoryId = await CategoryIdAsync(client), isActive = false };
        (await client.PutAsJsonAsync($"/api/fixed-expenses/{id}", body)).EnsureSuccessStatusCode();
        await RunAsync();

        var transaction = Assert.Single(await TransactionsAsync(id));
        Assert.Equal(new DateOnly(2026, 12, 10), transaction.Date);
        Assert.Equal(17000m, transaction.Amount);
        Assert.Equal("넷플릭스", transaction.Memo);
        // 12월분은 적었으므로 다음은 1월
        Assert.Equal(new DateOnly(2027, 1, 15), (await FindAsync(id)).NextDate);
    }

    // 고정 지출이 적은 거래: 금액만 고치면 "고정" 연결이 남고, 수입으로 바꾸면 끊긴다
    [Fact]
    public async Task EditingRecordedTransaction_KeepsLinkOnlyWhileExpense()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = await CreateAsync(client, paymentDay: 10);
        await RunAsync();
        var transactionId = Assert.Single(await TransactionsAsync(id)).Id;
        var url = $"/api/transactions/{transactionId}";

        (await client.PutAsJsonAsync(url, new { date = "2026-12-10", type = "Expense", categoryId = await CategoryIdAsync(client), amount = 15000 })).EnsureSuccessStatusCode();
        Assert.Equal(15000m, Assert.Single(await TransactionsAsync(id)).Amount);

        (await client.PutAsJsonAsync(url, new { date = "2026-12-10", type = "Income", categoryId = await CategoryIdAsync(client, "급여"), amount = 15000 })).EnsureSuccessStatusCode();
        Assert.Empty(await TransactionsAsync(id));
    }

    // 여러 사용자를 한 번에 처리해도 각자의 가계부에만 적힌다
    [Fact]
    public async Task Records_EachUsersExpenseToOwnLedger()
    {
        var clientA = await _server.RegisterAndLoginAsync();
        var clientB = await _server.RegisterAndLoginAsync();
        await CreateAsync(clientA, paymentDay: 10, amount: 1000);
        await CreateAsync(clientB, paymentDay: 10, amount: 2000);

        await RunAsync();

        const string url = "/api/transactions/monthly?year=2026&month=12";
        Assert.Equal(1000m, (await clientA.GetFromJsonAsync<JsonElement>(url)).GetProperty("expense").GetDecimal());
        Assert.Equal(2000m, (await clientB.GetFromJsonAsync<JsonElement>(url)).GetProperty("expense").GetDecimal());
    }

    // 읽은 뒤 자동 기록이 끼어들면, 옛 값으로 저장하려는 쪽이 거절된다 (낙관적 동시성)
    [Fact]
    public async Task StaleUpdate_IsRejected()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = await CreateAsync(client, paymentDay: 10);
        await using var db = _server.CreateDb();
        var stale = await db.FixedExpenses.IgnoreQueryFilters().SingleAsync(f => f.Id == id);

        await RunAsync();
        stale.NextDate = new DateOnly(2026, 12, 20);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
    }

    // 자동으로 적힌 거래가 있어도 사용자 삭제가 외래 키에 막히지 않는다
    [Fact]
    public async Task DeletingUser_RemovesFixedExpenseAndRecordedTransactions()
    {
        var client = await _server.RegisterAndLoginAsync();
        var id = await CreateAsync(client, paymentDay: 10);
        await RunAsync();
        var userId = Assert.Single(await TransactionsAsync(id)).UserId;

        await using var db = _server.CreateDb();
        await db.Users.Where(u => u.Id == userId).ExecuteDeleteAsync();

        Assert.False(await db.FixedExpenses.IgnoreQueryFilters().AnyAsync(f => f.UserId == userId));
        Assert.False(await db.Transactions.IgnoreQueryFilters().AnyAsync(t => t.UserId == userId));
    }

    // ---- 테스트 도우미 ----

    // ActivatorUtilities.CreateInstance: 생성자에 필요한 것을 서버에 등록된 것으로 채워 객체를 만든다
    private Task RunAsync() =>
        ActivatorUtilities.CreateInstance<FixedExpenseWorker>(_server.Services).RunOnceAsync(CancellationToken.None);

    private async Task<List<Transaction>> TransactionsAsync(int fixedExpenseId)
    {
        await using var db = _server.CreateDb();
        return await db.Transactions.IgnoreQueryFilters().Where(t => t.FixedExpenseId == fixedExpenseId).OrderBy(t => t.Date).ToListAsync();
    }

    private async Task<FixedExpense> FindAsync(int id)
    {
        await using var db = _server.CreateDb();
        return await db.FixedExpenses.IgnoreQueryFilters().SingleAsync(f => f.Id == id);
    }

    private static async Task<int> CreateAsync(HttpClient client, int paymentDay, decimal amount = 17000, int? accountId = null, bool? isActive = null) =>
        await PostAsync(client, "/api/fixed-expenses",
            new { name = "넷플릭스", amount, paymentDay, categoryId = await CategoryIdAsync(client), accountId, isActive });

    private static async Task<int> CategoryIdAsync(HttpClient client, string name = "문화·여가") =>
        (await client.GetFromJsonAsync<JsonElement>("/api/categories")).EnumerateArray()
            .Single(c => c.GetProperty("name").GetString() == name).GetProperty("id").GetInt32();

    private static async Task<int> PostAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }
}
