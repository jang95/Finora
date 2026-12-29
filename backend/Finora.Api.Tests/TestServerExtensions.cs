using System.Net;
using System.Net.Http.Json;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Finora.Api.Services.Ai;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Finora.Api.Tests;

// 여러 테스트 클래스가 함께 쓰는 도우미 (확장 메서드: server.RegisterAndLoginAsync()처럼 부른다)
public static class TestServerExtensions
{
    public const string Password = "password1";

    // Secure Cookie는 HTTPS 요청에만 다시 보내지므로 테스트 client 주소도 https로 둔다.
    public static HttpClient CreateHttpsClient(this WebApplicationFactory<Program> server) =>
        server.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

    // 초대코드 발급 → 가입 API → 로그인 API. 로그인 Cookie를 가진 client를 돌려준다. (새 사용자 한 명)
    public static async Task<HttpClient> RegisterAndLoginAsync(this WebApplicationFactory<Program> server)
    {
        var email = $"user-{Guid.NewGuid():N}@example.com";
        var inviteCode = $"TEST-{Guid.NewGuid():N}"[..14].ToUpperInvariant();
        await using (var db = server.CreateDb())
        {
            db.InviteCodes.Add(new InviteCode { Code = inviteCode, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var client = server.CreateHttpsClient();
        var register = await client.PostAsJsonAsync("/api/auth/register", new { inviteCode, email, password = Password });
        Assert.Equal(HttpStatusCode.NoContent, register.StatusCode);
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    // 테스트 서버와 같은 DB에 직접 접속하는 DbContext (테스트 데이터 준비·결과 확인용).
    // 로그인한 요청이 아니므로 Global Query Filter 때문에 사용자 소유 데이터는 보이지 않는다. 필요하면 IgnoreQueryFilters()를 쓴다.
    public static FinoraDbContext CreateDb(this WebApplicationFactory<Program> server) =>
        server.Services.CreateScope().ServiceProvider.GetRequiredService<FinoraDbContext>();

    // AI 분석을 "설정 안 됨"으로 덮는다 (결정 D38, D39). User Secrets·appsettings에 실제 키·주소가 있어도
    // 테스트는 절대 Claude API·Ollama를 부르지 않는다: 키와 Ollama 주소를 모두 빈 값으로.
    // AI가 필요한 테스트는 WithAiFake로 가짜 설정 + 가짜 클라이언트를 함께 넣는다
    public static IWebHostBuilder DisableAi(this IWebHostBuilder builder) => builder
        .UseSetting("Ai:Provider", "Ollama")
        .UseSetting("Ai:OllamaBaseUrl", "")
        .UseSetting("Ai:AnthropicApiKey", "");

    // "설정됨"으로 보이게 가짜 주소를 넣고, AI 호출은 가짜 클라이언트로 바꿔 끼운다.
    // 주소는 .invalid(실제로 존재할 수 없는 도메인)라 혹시 가짜가 빠져도 밖으로 나가지 않는다.
    // ConfigureTestServices: Program.cs 등록이 끝난 뒤에 실행돼서, 같은 타입을 다시 등록하면 이쪽이 쓰인다
    public static IWebHostBuilder WithAiFake(this IWebHostBuilder builder, FakeAiAnalysisClient fake) => builder
        .UseSetting("Ai:Provider", "Ollama")
        .UseSetting("Ai:OllamaBaseUrl", "http://ollama.invalid:11434")
        .UseSetting("Ai:AnthropicApiKey", "")
        .ConfigureTestServices(services => services.AddSingleton<IAiAnalysisClient>(fake));

    // Migration 테스트용: 사용자 한 명을 처음(AddIdentity) 때부터 있던 칸만으로 넣고 Id를 돌려준다.
    // 이전 Migration까지만 적용한 DB에는 뒤에 추가된 사용자 칸(AiConsentAt 등, 결정 D38)이 아직 없다.
    // 지금의 FinoraUser로 db.Users.Add를 하면 EF Core가 없는 칸까지 INSERT해서 실패하므로 SQL로 직접 넣는다.
    // ExecuteSqlAsync($"... {값}"): 문자열 보간의 {값}은 글자로 붙지 않고 SQL 매개변수로 안전하게 전달된다
    public static async Task<string> InsertUserWithOriginalColumnsAsync(this FinoraDbContext db)
    {
        var id = Guid.NewGuid().ToString();
        var userName = $"user-{Guid.NewGuid():N}@example.com";
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "AspNetUsers" ("Id", "UserName", "CreatedAt", "EmailConfirmed", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
            VALUES ({id}, {userName}, {DateTime.UtcNow}, false, false, false, false, 0)
            """);
        return id;
    }

    // 고정 지출 작업자를 끈다 (결정 D40). 테스트 도중 뒤에서 거래가 생기지 않게 하고, 필요한 테스트는 RunOnceAsync를 직접 부른다
    public static IWebHostBuilder DisableFixedExpenseWorker(this IWebHostBuilder builder) =>
        builder.UseSetting("FixedExpenses:RecordEnabled", "false");

    // 시세 API 설정을 "꺼짐"으로 덮는다. 테스트 서버가 실제 외부 API를 부르지 않게 한다 (결정 D37)
    public static IWebHostBuilder DisableMarketData(this IWebHostBuilder builder) => builder
        .UseSetting("MarketData:RefreshEnabled", "false")
        .UseSetting("MarketData:DataGoKrServiceKey", "")
        .UseSetting("MarketData:KoreaEximAuthKey", "");

    // 수입 대분류를 처음부터 있던 컬럼만으로 넣는다. db.Categories.Add는 지금 Entity의 모든 컬럼(예: ExcludedFromStatistics)에
    // 값을 넣으려 해서, 옛 Migration까지만 적용한 DB에서는 실패한다 (InsertUserWithOriginalColumnsAsync와 같은 이유)
    public static async Task InsertIncomeCategoriesWithOriginalColumnsAsync(this FinoraDbContext db, string userId, params string[] names)
    {
        for (var i = 0; i < names.Length; i++)
        {
            // ExecuteSqlAsync의 {값}은 문자열로 이어 붙지 않고 SQL 매개변수로 전달된다
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "Categories" ("UserId", "Name", "Type", "SortOrder", "CreatedAt", "UpdatedAt")
                VALUES ({userId}, {names[i]}, 'Income', {i}, now(), now())
                """);
        }
    }
}
