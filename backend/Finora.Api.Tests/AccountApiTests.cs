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

    private record SummaryDto(decimal AccountTotal, decimal SavingTotal, decimal TotalAssets);

    [Fact]
    public async Task Summary_AddsAccountsAndSavings()
    {
        var client = await _server.RegisterAndLoginAsync();
        // 아무것도 없으면 모두 0
        Assert.Equal(new SummaryDto(0, 0, 0), await client.GetFromJsonAsync<SummaryDto>("/api/accounts/summary"));

        await CreateAsync(client, Body(name: "통장", openingBalance: 1000000));
        await CreateAsync(client, Body(name: "마이너스 통장", openingBalance: -300000));
        // 사용 안 함 계좌에 남은 돈도 총자산에 들어간다
        var old = await CreateAsync(client, Body(name: "옛 통장", openingBalance: 50000));
        (await client.PutAsJsonAsync($"/api/accounts/{old.Id}", Body(name: "옛 통장", openingBalance: 50000, isActive: false))).EnsureSuccessStatusCode();

        var saving = await client.PostAsJsonAsync("/api/savings", new { name = "비상금", kind = "Free", startDate = "2026-01-01", openingAmount = 200000 });
        var savingId = (await saving.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        (await client.PostAsJsonAsync($"/api/savings/{savingId}/entries", new { date = "2026-01-02", type = "Withdrawal", amount = 30000 })).EnsureSuccessStatusCode();

        Assert.Equal(new SummaryDto(750000, 170000, 920000), await client.GetFromJsonAsync<SummaryDto>("/api/accounts/summary"));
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
