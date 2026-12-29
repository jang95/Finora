using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Finora.Api.Tests;

// 사용자 분리 자동 테스트 (Phase 4 완료 기준, 계획서 9장).
// 사용자 A와 B를 실제 가입 API로 만들고, 각자 로그인한 client로 서로의 데이터가 섞이지 않는지 확인한다.
// 사용자 소유 API가 늘어날 때마다(Phase 5~) 이 클래스에 같은 방식의 테스트를 추가한다.
public class UserIsolationTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private readonly WebApplicationFactory<Program> _server =
        factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000"));

    // Frontend와 같은 모양으로 응답을 받는다. (enum은 문자열)
    private record CategoryDto(int Id, string Name, string Type);

    [Fact]
    public async Task Categories_EachUserSeesOnlyOwnCategories()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();

        var categoriesA = await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories");
        var categoriesB = await clientB.GetFromJsonAsync<List<CategoryDto>>("/api/categories");

        // 둘 다 기본 카테고리를 같은 개수로 받지만, Id는 하나도 겹치지 않아야 한다. (각자 자기 행만 받음)
        var expectedCount = DefaultCategories.CreateFor("any").Count;
        Assert.Equal(expectedCount, categoriesA!.Count);
        Assert.Equal(expectedCount, categoriesB!.Count);
        Assert.Empty(categoriesA.Select(c => c.Id).Intersect(categoriesB.Select(c => c.Id)));
        Assert.Contains(categoriesA, c => c.Name == "식비" && c.Type == "Expense");
    }

    [Fact]
    public async Task Categories_ShowsNewCategoryOnlyToOwner()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var userIdA = await UserIdOfAsync(clientA);

        // A의 카테고리를 DB에 직접 하나 추가한다. (추가 API는 Phase 5)
        await using (var db = CreateDb())
        {
            var now = DateTime.UtcNow;
            db.Categories.Add(new Category
            {
                UserId = userIdA, Name = "A만의 카테고리", Type = CategoryType.Expense, CreatedAt = now, UpdatedAt = now,
            });
            await db.SaveChangesAsync();
        }

        var categoriesA = await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories");
        var categoriesB = await clientB.GetFromJsonAsync<List<CategoryDto>>("/api/categories");

        Assert.Contains(categoriesA!, c => c.Name == "A만의 카테고리");
        // 남의 카테고리는 통계에서 빼는 설정도 바꿀 수 없다 (결정 D43)
        var foodA = categoriesA!.Single(c => c.Name == "식비").Id;
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PutAsJsonAsync($"/api/categories/{foodA}/statistics", new { excluded = true })).StatusCode);
        Assert.DoesNotContain(categoriesB!, c => c.Name == "A만의 카테고리");
    }

    [Fact]
    public async Task Categories_IgnoresUserIdSentInRequest()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var userIdA = await UserIdOfAsync(clientA);
        var ownCount = (await clientB.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Count;

        // B가 URL에 A의 UserId를 넣어 보내도 서버는 인증 정보(B)만 본다.
        var response = await clientB.GetFromJsonAsync<List<CategoryDto>>($"/api/categories?userId={userIdA}");

        Assert.Equal(ownCount, response!.Count);
        var idsA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Select(c => c.Id);
        Assert.Empty(response.Select(c => c.Id).Intersect(idsA));
    }

    [Fact]
    public async Task Categories_WhenNotLoggedIn_Returns401()
    {
        var response = await CreateClient().GetAsync("/api/categories");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Categories_CannotRenameOrDeleteOtherUsersCategory_Returns404()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var categoryOfA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))![0];

        // B가 A의 카테고리 Id로 이름 변경·삭제를 시도한다.
        var rename = await clientB.PutAsJsonAsync($"/api/categories/{categoryOfA.Id}", new { name = "B가 바꿈" });
        var delete = await clientB.DeleteAsync($"/api/categories/{categoryOfA.Id}");

        // 403이 아니라 404: 남의 데이터가 있는지조차 알려주지 않는다. (계획서 9장)
        Assert.Equal(HttpStatusCode.NotFound, rename.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        // A의 카테고리는 그대로 남아 있다.
        var afterA = await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories");
        Assert.Contains(afterA!, c => c.Id == categoryOfA.Id && c.Name == categoryOfA.Name);
    }

    [Fact]
    public async Task Categories_CannotCreateSubcategoryUnderOtherUsersCategory()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var categoryOfA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))![0];

        // B가 A의 카테고리 Id를 상위 카테고리로 보낸다. B에게는 "없는 카테고리"로 보여야 한다.
        var response = await clientB.PostAsJsonAsync("/api/categories", new { name = "B의 하위", parentId = categoryOfA.Id });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("errors").TryGetProperty("ParentId", out _));
        // A의 목록에도, B의 목록에도 생기지 않았다.
        Assert.DoesNotContain((await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!, c => c.Name == "B의 하위");
        Assert.DoesNotContain((await clientB.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!, c => c.Name == "B의 하위");
    }

    [Fact]
    public async Task Transactions_OtherUserCannotSeeUpdateOrDelete()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var foodA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "식비").Id;
        var foodB = (await clientB.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "식비").Id;
        var created = await clientA.PostAsJsonAsync("/api/transactions",
            new { date = "2026-10-14", type = "Expense", categoryId = foodA, amount = 10000 });
        var transactionId = (await created.Content.ReadFromJsonAsync<Dictionary<string, JsonElement>>())!["id"].GetInt32();

        // B: 같은 달을 조회해도 A의 거래는 없다
        var monthlyB = await clientB.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=10");
        // B: A의 거래 Id로 수정·삭제 → 404
        var update = await clientB.PutAsJsonAsync($"/api/transactions/{transactionId}",
            new { date = "2026-10-14", type = "Expense", categoryId = foodB, amount = 1 });
        var delete = await clientB.DeleteAsync($"/api/transactions/{transactionId}");

        Assert.Equal(0, monthlyB.GetProperty("days").GetArrayLength());
        Assert.Equal(0m, monthlyB.GetProperty("expense").GetDecimal());
        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        // A의 거래는 그대로
        var monthlyA = await clientA.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=10");
        Assert.Equal(10000m, monthlyA.GetProperty("expense").GetDecimal());
    }

    [Fact]
    public async Task Transactions_CannotUseOtherUsersCategory()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var foodA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "식비").Id;

        // B가 A의 카테고리 Id를 넣어 거래를 등록하려고 한다 → 내 카테고리가 아니므로 거절
        var response = await clientB.PostAsJsonAsync("/api/transactions",
            new { date = "2026-10-14", type = "Expense", categoryId = foodA, amount = 10000 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("errors").TryGetProperty("CategoryId", out _));
    }

    [Fact]
    public async Task Statistics_SummaryIncludesOnlyOwnTransactions()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var foodA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "식비").Id;
        await clientA.PostAsJsonAsync("/api/transactions",
            new { date = "2026-10-14", type = "Expense", categoryId = foodA, amount = 10000 });

        // const: 바뀌지 않는 값. 메서드 안에서도 쓸 수 있다. A·B가 같은 주소를 조회하게 한 번만 적는다.
        const string url = "/api/statistics/summary?from=2026-10-01&to=2026-10-31";
        var summaryA = await clientA.GetFromJsonAsync<JsonElement>(url);
        var summaryB = await clientB.GetFromJsonAsync<JsonElement>(url);

        // A의 지출은 A의 기간 합계·누적 총자산에만 들어간다
        Assert.Equal(10000m, summaryA.GetProperty("expense").GetDecimal());
        Assert.Equal(-10000m, summaryA.GetProperty("totalAssets").GetDecimal());
        Assert.Equal(0m, summaryB.GetProperty("expense").GetDecimal());
        Assert.Equal(0m, summaryB.GetProperty("totalAssets").GetDecimal());

        // 카테고리별·월별 통계도 마찬가지
        const string period = "?from=2026-10-01&to=2026-10-31";
        var categoriesB = await clientB.GetFromJsonAsync<JsonElement>("/api/statistics/categories" + period);
        var monthlyB = await clientB.GetFromJsonAsync<JsonElement>("/api/statistics/monthly" + period);
        Assert.Equal(0, categoriesB.GetArrayLength());
        Assert.Equal(0m, monthlyB[0].GetProperty("expense").GetDecimal());
        var categoriesA = await clientA.GetFromJsonAsync<JsonElement>("/api/statistics/categories" + period);
        Assert.Equal(1, categoriesA.GetArrayLength());
    }

    [Fact]
    public async Task Statistics_CannotDrillDownIntoOtherUsersCategory()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var categoryOfA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))![0];

        // B가 A의 카테고리 Id로 "펼치기"를 요청한다. B에게는 없는 카테고리로 보여야 한다.
        var response = await clientB.GetAsync($"/api/statistics/categories?from=2026-10-01&to=2026-10-31&parentId={categoryOfA.Id}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Dashboard_ShowsOnlyOwnRecentTransactions()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var foodA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "식비").Id;
        await clientA.PostAsJsonAsync("/api/transactions",
            new { date = "2026-10-14", type = "Expense", categoryId = foodA, amount = 10000, memo = "A의 거래" });

        var dashboardA = await clientA.GetFromJsonAsync<JsonElement>("/api/dashboard");
        var dashboardB = await clientB.GetFromJsonAsync<JsonElement>("/api/dashboard");

        // 최근 거래 목록은 금액·메모가 그대로 보이므로 특히 남의 것이 섞이면 안 된다
        Assert.Equal(1, dashboardA.GetProperty("recentTransactions").GetArrayLength());
        Assert.Equal(0, dashboardB.GetProperty("recentTransactions").GetArrayLength());
    }

    [Fact]
    public async Task Statistics_TopExpensesShowsOnlyOwnTransactions()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var foodA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "식비").Id;
        await clientA.PostAsJsonAsync("/api/transactions", new { date = "2026-10-14", type = "Expense", categoryId = foodA, amount = 10000, memo = "A의 큰 지출" });

        var topB = await clientB.GetFromJsonAsync<JsonElement>("/api/statistics/top-expenses?from=2026-10-01&to=2026-10-31");

        // 거래 목록이 그대로 나가는 API라 특히 남의 것이 섞이면 안 된다
        Assert.Equal(0, topB.GetArrayLength());
    }

    [Fact]
    public async Task Statistics_DailyIncludesOnlyOwnTransactions()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var foodA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "식비").Id;
        await clientA.PostAsJsonAsync("/api/transactions", new { date = "2026-10-14", type = "Expense", categoryId = foodA, amount = 10000 });

        var dailyB = await clientB.GetFromJsonAsync<JsonElement>("/api/statistics/daily?from=2026-10-14&to=2026-10-14");

        // B의 10월 14일은 A의 지출이 섞이지 않고 0이어야 한다
        Assert.Equal(0m, dailyB[0].GetProperty("expense").GetDecimal());
        Assert.Equal(0m, dailyB[0].GetProperty("cumulativeExpense").GetDecimal());
    }

    [Fact]
    public async Task Accounts_OtherUserCannotSeeChangeOrDelete()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var body = new { name = "통장", type = "Bank", openingBalance = 100000, openingDate = "2026-01-01" };
        var created = await clientA.PostAsJsonAsync("/api/accounts", body);
        var accountA = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        Assert.Equal(0, (await clientB.GetFromJsonAsync<JsonElement>("/api/accounts")).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PutAsJsonAsync($"/api/accounts/{accountA}", body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"/api/accounts/{accountA}")).StatusCode);
        Assert.Equal(0m, (await clientB.GetFromJsonAsync<JsonElement>("/api/accounts/summary")).GetProperty("totalAssets").GetDecimal());
        // A의 계좌를 B의 거래에 연결할 수 없다
        var categoryB = (await clientB.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "식비").Id;
        var linked = await clientB.PostAsJsonAsync("/api/transactions",
            new { date = "2026-10-14", type = "Expense", categoryId = categoryB, amount = 1000, accountId = accountA });
        Assert.Equal(HttpStatusCode.BadRequest, linked.StatusCode);
        // 이름 중복 검사는 내 계좌끼리만: B도 같은 이름을 쓸 수 있다
        Assert.Equal(HttpStatusCode.Created, (await clientB.PostAsJsonAsync("/api/accounts", body)).StatusCode);

        Assert.Equal(1, (await clientA.GetFromJsonAsync<JsonElement>("/api/accounts")).GetArrayLength());
    }

    [Fact]
    public async Task Transfers_CannotUseOtherUsersAccount()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        async Task<int> CreateAccountAsync(HttpClient client, string name)
        {
            var response = await client.PostAsJsonAsync("/api/accounts", new { name, type = "Bank", openingBalance = 100000, openingDate = "2026-01-01" });
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        }
        var accountA = await CreateAccountAsync(clientA, "A의 통장");
        var accountB = await CreateAccountAsync(clientB, "B의 통장");
        var otherB = await CreateAccountAsync(clientB, "B의 지갑");

        // B가 A의 계좌로 보내거나 A의 계좌에서 꺼낼 수 없다 (남의 계좌는 없는 계좌와 같다 → 400)
        var toA = await clientB.PostAsJsonAsync("/api/transactions", new { date = "2026-03-15", type = "Transfer", amount = 1000, accountId = accountB, toAccountId = accountA });
        var fromA = await clientB.PostAsJsonAsync("/api/transactions", new { date = "2026-03-15", type = "Transfer", amount = 1000, accountId = accountA, toAccountId = accountB });
        Assert.Equal(HttpStatusCode.BadRequest, toA.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, fromA.StatusCode);
        // B의 이체를 수정해서 A의 계좌로 바꾸는 것도 안 된다
        var own = await clientB.PostAsJsonAsync("/api/transactions", new { date = "2026-03-15", type = "Transfer", amount = 1000, accountId = accountB, toAccountId = otherB });
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
        var ownId = (await own.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var changed = await clientB.PutAsJsonAsync($"/api/transactions/{ownId}", new { date = "2026-03-15", type = "Transfer", amount = 1000, accountId = accountB, toAccountId = accountA });
        Assert.Equal(HttpStatusCode.BadRequest, changed.StatusCode);

        // A의 잔액은 그대로
        Assert.Equal(100000m, (await clientA.GetFromJsonAsync<JsonElement>("/api/accounts"))[0].GetProperty("balance").GetDecimal());
    }

    [Fact]
    public async Task SavingEntries_CannotUseOtherUsersAccount()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var accountResponse = await clientA.PostAsJsonAsync("/api/accounts", new { name = "A의 통장", type = "Bank", openingBalance = 100000, openingDate = "2026-01-01" });
        var accountA = (await accountResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var savingB = await CreateFreeSavingAsync(clientB);

        // B가 자기 저금 입금·출금에 A의 계좌를 연결할 수 없다 (남의 계좌는 없는 계좌와 같다 → 400)
        var deposit = await clientB.PostAsJsonAsync($"/api/savings/{savingB}/entries", new { date = "2026-03-15", type = "Deposit", amount = 1000, accountId = accountA });
        Assert.Equal(HttpStatusCode.BadRequest, deposit.StatusCode);
        // 자기 기록을 수정해서 A의 계좌로 바꾸는 것도 안 된다
        var own = await clientB.PostAsJsonAsync($"/api/savings/{savingB}/entries", new { date = "2026-03-15", type = "Deposit", amount = 1000 });
        var ownId = (await own.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var changed = await clientB.PutAsJsonAsync($"/api/savings/{savingB}/entries/{ownId}", new { date = "2026-03-15", type = "Deposit", amount = 1000, accountId = accountA });
        Assert.Equal(HttpStatusCode.BadRequest, changed.StatusCode);

        // 만기 수령·중도해지의 받는 계좌로도 A의 계좌를 고를 수 없다
        var depositResponse = await clientB.PostAsJsonAsync("/api/savings", new
        {
            name = "B의 예금", kind = "Deposit", startDate = "2026-02-01", maturityDate = "2027-02-01", interestRate = 3.2, openingAmount = 50000,
        });
        var depositB = (await depositResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var close = await clientB.PostAsJsonAsync($"/api/savings/{depositB}/close", new { type = "Cancel", date = "2026-06-01", accountId = accountA });
        Assert.Equal(HttpStatusCode.BadRequest, close.StatusCode);

        // A의 잔액은 그대로
        Assert.Equal(100000m, (await clientA.GetFromJsonAsync<JsonElement>("/api/accounts"))[0].GetProperty("balance").GetDecimal());
    }

    [Fact]
    public async Task Savings_OtherUserCannotSeeChangeOrRecordIntoSaving()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var savingA = await CreateFreeSavingAsync(clientA);
        var entryA = await clientA.PostAsJsonAsync($"/api/savings/{savingA}/entries", new { date = "2026-03-01", type = "Deposit", amount = 5000 });
        var entryIdA = (await entryA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var body = new { name = "B가 바꿈", kind = "Free", startDate = "2026-01-01" };
        var entryBody = new { date = "2026-03-02", type = "Deposit", amount = 1 };

        // B: 목록에 A의 저금이 없고, A의 저금·기록 Id로 하는 모든 요청은 404
        var listB = await clientB.GetFromJsonAsync<JsonElement>("/api/savings");
        Assert.Equal(0, listB.GetArrayLength());
        var responses = new[]
        {
            await clientB.GetAsync($"/api/savings/{savingA}"),
            await clientB.PutAsJsonAsync($"/api/savings/{savingA}", body),
            await clientB.PutAsJsonAsync($"/api/savings/{savingA}/status", new { status = "Archived" }),
            await clientB.PostAsJsonAsync($"/api/savings/{savingA}/close", new { type = "Cancel", date = "2026-03-03" }),
            await clientB.PostAsJsonAsync($"/api/savings/{savingA}/entries", entryBody),
            await clientB.PutAsJsonAsync($"/api/savings/{savingA}/entries/{entryIdA}", entryBody),
            await clientB.DeleteAsync($"/api/savings/{savingA}/entries/{entryIdA}"),
            await clientB.DeleteAsync($"/api/savings/{savingA}"),
        };
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));

        // A의 저금·기록은 그대로
        var detailA = await clientA.GetFromJsonAsync<JsonElement>($"/api/savings/{savingA}");
        Assert.Equal("A의 저금", detailA.GetProperty("saving").GetProperty("name").GetString());
        Assert.Equal("Active", detailA.GetProperty("saving").GetProperty("status").GetString());
        Assert.Equal(5000m, detailA.GetProperty("saving").GetProperty("balance").GetDecimal());
    }

    [Fact]
    public async Task Savings_CannotTouchOtherUsersEntryThroughOwnSaving()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var savingA = await CreateFreeSavingAsync(clientA);
        var savingB = await CreateFreeSavingAsync(clientB);
        var entryA = await clientA.PostAsJsonAsync($"/api/savings/{savingA}/entries", new { date = "2026-03-01", type = "Deposit", amount = 5000 });
        var entryIdA = (await entryA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        // B가 자기 저금 주소에 A의 기록 Id를 넣는다 → 기록이 B의 것이 아니므로 404
        var update = await clientB.PutAsJsonAsync($"/api/savings/{savingB}/entries/{entryIdA}", new { date = "2026-03-02", type = "Deposit", amount = 1 });
        var delete = await clientB.DeleteAsync($"/api/savings/{savingB}/entries/{entryIdA}");

        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }

    [Fact]
    public async Task Savings_InterestCannotUseOtherUsersCategory_AndDefaultIsOwnCategory()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var interestA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "이자").Id;
        var interestB = (await clientB.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "이자").Id;
        var savingB = await CreateFreeSavingAsync(clientB);

        // B가 A의 "이자" 카테고리 Id를 넣는다 → 내 카테고리가 아니므로 거절
        var withA = await clientB.PostAsJsonAsync($"/api/savings/{savingB}/entries",
            new { date = "2026-03-31", type = "Interest", amount = 100, categoryId = interestA });
        Assert.Equal(HttpStatusCode.BadRequest, withA.StatusCode);
        Assert.True((await withA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("CategoryId", out _));

        // 카테고리를 비우면 B 자신의 "이자" 카테고리가 쓰이고, 거래도 B의 가계부에만 생긴다
        var byDefault = await clientB.PostAsJsonAsync($"/api/savings/{savingB}/entries",
            new { date = "2026-03-31", type = "Interest", amount = 100 });
        Assert.Equal(interestB, (await byDefault.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("categoryId").GetInt32());
        var monthlyA = await clientA.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3");
        var monthlyB = await clientB.GetFromJsonAsync<JsonElement>("/api/transactions/monthly?year=2026&month=3");
        Assert.Equal(0m, monthlyA.GetProperty("income").GetDecimal());
        Assert.Equal(100m, monthlyB.GetProperty("income").GetDecimal());
    }

    [Fact]
    public async Task DashboardLayouts_EachUserHasOwnLayout()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();

        // A만 배치를 저장한다 (기간 요약을 숨김)
        await clientA.PutAsJsonAsync("/api/dashboard-layouts/statistics",
            new { items = new[] { new { id = "summary", size = "full", hidden = true } } });

        var layoutA = await clientA.GetFromJsonAsync<JsonElement>("/api/dashboard-layouts/statistics");
        var layoutB = await clientB.GetFromJsonAsync<JsonElement>("/api/dashboard-layouts/statistics");

        // A는 저장한 배치, B는 아직 없음(빈 배열). 같은 주소(statistics)라도 사용자마다 다른 행이다
        Assert.Equal(1, layoutA.GetProperty("items").GetArrayLength());
        Assert.Equal(0, layoutB.GetProperty("items").GetArrayLength());

        // B가 저장해도 A의 배치는 바뀌지 않는다 (덮어쓰기는 자기 행만)
        await clientB.PutAsJsonAsync("/api/dashboard-layouts/statistics",
            new { items = new[] { new { id = "monthlyTotals", size = "half", hidden = false } } });
        layoutA = await clientA.GetFromJsonAsync<JsonElement>("/api/dashboard-layouts/statistics");
        Assert.Equal("summary", layoutA.GetProperty("items")[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Savings_SummaryCountsOnlyOwnEntries()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var savingA = await CreateFreeSavingAsync(clientA);
        var deposit = await clientA.PostAsJsonAsync($"/api/savings/{savingA}/entries", new { date = "2026-03-01", type = "Deposit", amount = 70000 });
        Assert.Equal(HttpStatusCode.Created, deposit.StatusCode);

        // B의 기간 합계에는 A의 입금이 섞이지 않는다 (Global Query Filter)
        var summaryB = await clientB.GetFromJsonAsync<JsonElement>("/api/savings/summary?from=2026-01-01&to=2026-12-31");
        Assert.Equal(0m, summaryB.GetProperty("netSaved").GetDecimal());
        Assert.Equal(0m, summaryB.GetProperty("totalBalance").GetDecimal());

        var summaryA = await clientA.GetFromJsonAsync<JsonElement>("/api/savings/summary?from=2026-01-01&to=2026-12-31");
        Assert.Equal(70000m, summaryA.GetProperty("netSaved").GetDecimal());
    }

    [Fact]
    public async Task Stocks_OtherUserCannotSeeChangeDeleteOrUseAccount()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var accountBody = new { name = "증권 계좌", type = "Brokerage", openingBalance = 0, openingDate = "2026-01-01" };
        var accountResponse = await clientA.PostAsJsonAsync("/api/accounts", accountBody);
        var accountA = (await accountResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var stockBody = new { accountId = accountA, name = "가짜전자" };
        var stockResponse = await clientA.PostAsJsonAsync("/api/stocks", stockBody);
        Assert.Equal(HttpStatusCode.Created, stockResponse.StatusCode);
        var stockA = (await stockResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        Assert.Equal(0, (await clientB.GetFromJsonAsync<JsonElement>("/api/stocks")).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PutAsJsonAsync($"/api/stocks/{stockA}", stockBody)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"/api/stocks/{stockA}")).StatusCode);
        // A의 증권 계좌에 B가 종목을 만들 수 없다 (없는 계좌처럼 400)
        Assert.Equal(HttpStatusCode.BadRequest, (await clientB.PostAsJsonAsync("/api/stocks", stockBody)).StatusCode);

        // 거래: A의 종목 상세·거래 추가·수정·삭제 모두 B에게는 없는 것 (404)
        var tradeBody = new { type = "Buy", date = "2026-03-02", quantity = 10, price = 1000 };
        var tradeResponse = await clientA.PostAsJsonAsync($"/api/stocks/{stockA}/trades", tradeBody);
        var tradeA = (await tradeResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/stocks/{stockA}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PostAsJsonAsync($"/api/stocks/{stockA}/trades", tradeBody)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PutAsJsonAsync($"/api/stocks/{stockA}/trades/{tradeA}", tradeBody)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"/api/stocks/{stockA}/trades/{tradeA}")).StatusCode);
        // B가 자기 종목 Id에 A의 거래 Id를 붙여 보내도 404
        var accountB = (await (await clientB.PostAsJsonAsync("/api/accounts", accountBody)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var stockB = (await (await clientB.PostAsJsonAsync("/api/stocks", new { accountId = accountB, name = "가짜전자" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"/api/stocks/{stockB}/trades/{tradeA}")).StatusCode);
        // B의 배당을 A의 "배당" 카테고리로 기록할 수 없다 (남의 카테고리는 없는 것과 같다)
        var dividendCategoryA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "배당").Id;
        var dividendB = await clientB.PostAsJsonAsync($"/api/stocks/{stockB}/trades",
            new { type = "Dividend", date = "2026-06-20", amount = 1000, categoryId = dividendCategoryA });
        Assert.Equal(HttpStatusCode.BadRequest, dividendB.StatusCode);

        Assert.Equal(1, (await clientA.GetFromJsonAsync<JsonElement>("/api/stocks")).GetArrayLength());
        Assert.Equal(10m, (await clientA.GetFromJsonAsync<JsonElement>($"/api/stocks/{stockA}")).GetProperty("stock").GetProperty("quantity").GetDecimal());
    }

    [Fact]
    public async Task Stocks_OtherUserCannotChangePriceSource()
    {
        // 공용 종목(가짜)은 모두가 읽지만, 그 종목을 가리키는 사용자 종목의 가격 출처는 주인만 바꾼다 (결정 D37)
        await using (var db = _server.CreateDb())
        {
            db.Securities.Add(new Security { Code = "940001", Name = "가짜분리전자", Market = "KOSPI", ClosePrice = 10_000m, PriceDate = new DateOnly(2026, 12, 18), UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var accountBody = new { name = "증권 계좌", type = "Brokerage", openingBalance = 0, openingDate = "2026-01-01" };
        var accountA = (await (await clientA.PostAsJsonAsync("/api/accounts", accountBody)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var autoBody = new { accountId = accountA, name = "가짜분리전자", symbol = "940001", priceSource = "Auto" };
        var stockA = (await (await clientA.PostAsJsonAsync("/api/stocks", autoBody)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var manualBody = new { accountId = accountA, name = "가짜분리전자", symbol = "940001", currentPrice = 1, priceSource = "Manual" };
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PutAsJsonAsync($"/api/stocks/{stockA}", manualBody)).StatusCode);

        var stock = Assert.Single((await clientA.GetFromJsonAsync<List<JsonElement>>("/api/stocks"))!);
        Assert.Equal(("Auto", 10_000m), (stock.GetProperty("priceSource").GetString(), stock.GetProperty("currentPrice").GetDecimal()));
        // B도 공용 종목 검색은 할 수 있다 (사용자 데이터가 아니다)
        Assert.Single((await clientB.GetFromJsonAsync<List<JsonElement>>("/api/securities?q=940001"))!);
    }

    [Fact]
    public async Task AssetHistory_CountsOnlyOwnAccountsSavingsAndStocks()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var accountResponse = await clientA.PostAsJsonAsync("/api/accounts", new { name = "증권 계좌", type = "Brokerage", openingBalance = 500000, openingDate = "2026-01-01" });
        var accountA = (await accountResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var stockA = (await (await clientA.PostAsJsonAsync("/api/stocks", new { accountId = accountA, name = "가짜전자" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        (await clientA.PostAsJsonAsync($"/api/stocks/{stockA}/trades", new { type = "Buy", date = "2026-02-02", quantity = 10, price = 1000 })).EnsureSuccessStatusCode();
        var savingA = await CreateFreeSavingAsync(clientA);
        (await clientA.PostAsJsonAsync($"/api/savings/{savingA}/entries", new { date = "2026-02-03", type = "Deposit", amount = 70000 })).EnsureSuccessStatusCode();

        // B의 자산 변화에는 A의 계좌·저금·주식이 하나도 섞이지 않는다 (Global Query Filter)
        var historyB = await clientB.GetFromJsonAsync<JsonElement>("/api/accounts/history?from=2026-01-01&to=2026-03-31");
        Assert.Equal(3, historyB.GetArrayLength());
        Assert.All(historyB.EnumerateArray(), m => Assert.Equal(0m, m.GetProperty("totalAssets").GetDecimal()));

        var historyA = await clientA.GetFromJsonAsync<JsonElement>("/api/accounts/history?from=2026-01-01&to=2026-03-31");
        Assert.True(historyA[2].GetProperty("totalAssets").GetDecimal() > 500000m);
    }

    // AI 월간 분석 (결정 D38, D39): 남의 분석은 볼 수 없고, 내가 만들거나 동의를 끄면 내 것만 바뀐다.
    // 주소에 UserId가 없고 연·월만 있으므로, 같은 달을 두 사용자가 각각 갖는다
    [Fact]
    public async Task AiReports_EachUserSeesAndChangesOnlyOwn()
    {
        var fake = new FakeAiAnalysisClient();
        var server = factory.WithWebHostBuilder(b => b.UseSetting("Auth:LoginPermitPerMinute", "1000").WithAiFake(fake));
        var clientA = await server.RegisterAndLoginAsync();
        var clientB = await server.RegisterAndLoginAsync();
        foreach (var client in new[] { clientA, clientB })
            (await client.PutAsJsonAsync("/api/ai/consent", new { enabled = true })).EnsureSuccessStatusCode();

        fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("A의 분석"));
        Assert.Equal(HttpStatusCode.Accepted, (await clientA.PostAsync("/api/ai/reports/2026/11", null)).StatusCode);
        await WaitAiDoneAsync(clientA);

        // B는 A가 만든 같은 달 분석을 볼 수 없다
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync("/api/ai/reports/2026/11")).StatusCode);

        // B가 같은 달을 만들어도 A의 것을 덮어쓰지 않는다
        fake.Respond = () => FakeAiAnalysisClient.Completion(FakeAiAnalysisClient.ValidJson("B의 분석"));
        Assert.Equal(HttpStatusCode.Accepted, (await clientB.PostAsync("/api/ai/reports/2026/11", null)).StatusCode);
        await WaitAiDoneAsync(clientB);
        Assert.Equal("B의 분석", (await clientB.GetFromJsonAsync<JsonElement>("/api/ai/reports/2026/11")).GetProperty("report").GetProperty("summary").GetString());
        var reportA = await clientA.GetFromJsonAsync<JsonElement>("/api/ai/reports/2026/11");
        Assert.Equal("A의 분석", reportA.GetProperty("report").GetProperty("summary").GetString());

        // B가 동의를 끄면 B의 분석만 지워진다
        (await clientB.PutAsJsonAsync("/api/ai/consent", new { enabled = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync("/api/ai/reports/2026/11")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync("/api/ai/reports/2026/11")).StatusCode);
        var statusA = await clientA.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.True(statusA.GetProperty("consented").GetBoolean());
    }

    [Fact]
    public async Task FixedExpenses_OtherUserCannotSeeUpdateDeleteOrLink()
    {
        var clientA = await RegisterAndLoginAsync();
        var clientB = await RegisterAndLoginAsync();
        var foodA = (await clientA.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "식비").Id;
        var foodB = (await clientB.GetFromJsonAsync<List<CategoryDto>>("/api/categories"))!.Single(c => c.Name == "식비").Id;
        var account = await clientA.PostAsJsonAsync("/api/accounts", new { name = "A의 통장", type = "Bank", openingBalance = 0, openingDate = "2026-01-01" });
        var accountA = (await account.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var created = await clientA.PostAsJsonAsync("/api/fixed-expenses", new { name = "A의 구독", amount = 10000, paymentDay = 5, categoryId = foodA });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        // B: 목록·합계에 없고, A의 Id로 수정·삭제하면 404
        var listB = await clientB.GetFromJsonAsync<JsonElement>("/api/fixed-expenses");
        Assert.Equal(0, listB.GetProperty("items").GetArrayLength());
        Assert.Equal(0m, listB.GetProperty("monthlyTotal").GetDecimal());
        var upcomingB = await clientB.GetFromJsonAsync<JsonElement>("/api/fixed-expenses/upcoming");
        Assert.Equal(0, upcomingB.GetProperty("upcoming").GetArrayLength());
        var update = await clientB.PutAsJsonAsync($"/api/fixed-expenses/{id}", new { name = "B가 바꿈", amount = 1, paymentDay = 1, categoryId = foodB });
        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"/api/fixed-expenses/{id}")).StatusCode);

        // B: A의 카테고리·계좌를 자기 고정 지출에 연결할 수 없다
        var linkCategory = await clientB.PostAsJsonAsync("/api/fixed-expenses", new { name = "B", amount = 1, paymentDay = 1, categoryId = foodA });
        var linkAccount = await clientB.PostAsJsonAsync("/api/fixed-expenses", new { name = "B", amount = 1, paymentDay = 1, categoryId = foodB, accountId = accountA });
        Assert.Equal(HttpStatusCode.BadRequest, linkCategory.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, linkAccount.StatusCode);

        // A의 것은 그대로
        var itemA = (await clientA.GetFromJsonAsync<JsonElement>("/api/fixed-expenses")).GetProperty("items")[0];
        Assert.Equal("A의 구독", itemA.GetProperty("name").GetString());
        Assert.Equal(10000m, itemA.GetProperty("amount").GetDecimal());
    }

    // ---- 테스트 도우미 ----

    // AI 분석은 뒤에서 만들어진다 (결정 D39) → 상태가 generating이 아닐 때까지 GET으로 확인 (최대 30초)
    private static async Task WaitAiDoneAsync(HttpClient client)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while ((await client.GetFromJsonAsync<JsonElement>("/api/ai/reports/2026/11")).GetProperty("status").GetString() == "generating")
        {
            Assert.True(DateTime.UtcNow < deadline, "AI 분석이 30초 안에 끝나지 않았습니다.");
            await Task.Delay(50);
        }
    }

    // 자유저금 하나를 만들고 Id를 돌려준다 (가짜 데이터)
    private static async Task<int> CreateFreeSavingAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/savings", new { name = "A의 저금", kind = "Free", startDate = "2026-01-01" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private HttpClient CreateClient() => _server.CreateHttpsClient();

    private Task<HttpClient> RegisterAndLoginAsync() => _server.RegisterAndLoginAsync();

    private async Task<string> UserIdOfAsync(HttpClient client)
    {
        var me = await client.GetFromJsonAsync<Dictionary<string, string>>("/api/me");
        await using var db = CreateDb();
        return db.Users.Single(u => u.Email == me!["email"]).Id;
    }

    private FinoraDbContext CreateDb() => _server.CreateDb();
}
