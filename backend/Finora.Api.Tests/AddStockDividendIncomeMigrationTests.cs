using Finora.Api.Auth;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Testcontainers.PostgreSql;

namespace Finora.Api.Tests;

// Migration AddStockDividendIncome이 기존 사용자에게 "배당" 카테고리를 넣는 SQL을 확인한다 (결정 D31).
// 왜 컨테이너를 따로 띄우는지는 AddSavingsMigrationTests 설명 참고 (이전 Migration까지 → 기존 사용자 → 이번 Migration)
public class AddStockDividendIncomeMigrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18").Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task AddsDividendCategoryToExistingUsersOnce()
    {
        await using var db = CreateDb();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("AddStocks");

        // 기본 수입 카테고리가 있는 사람 / 이미 "배당"을 만든 사람 / 수입 카테고리가 없는 사람
        var withDefaults = await AddUserAsync(db, "급여", "용돈", "기타수입", "이자");
        var alreadyHasDividend = await AddUserAsync(db, "배당", "급여");
        var noIncome = await AddUserAsync(db);

        await migrator.MigrateAsync("AddStockDividendIncome");

        await using var check = CreateDb();
        var dividends = await check.Categories.IgnoreQueryFilters()
            .Where(c => c.Name == "배당" && c.Type == CategoryType.Income && c.ParentId == null)
            .ToListAsync();

        Assert.Equal(4, dividends.Single(c => c.UserId == withDefaults).SortOrder);
        Assert.Equal(0, dividends.Single(c => c.UserId == alreadyHasDividend).SortOrder);
        Assert.Equal(0, dividends.Single(c => c.UserId == noIncome).SortOrder);
    }

    private FinoraDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<FinoraDbContext>()
            .UseNpgsql(_postgres.GetConnectionString())
            .Options;
        return new FinoraDbContext(options, new CurrentUser(new HttpContextAccessor()));
    }

    private static async Task<string> AddUserAsync(FinoraDbContext db, params string[] incomeNames)
    {
        var user = new FinoraUser { UserName = $"user-{Guid.NewGuid():N}@example.com" };
        db.Users.Add(user);
        var now = DateTime.UtcNow;
        db.Categories.AddRange(incomeNames.Select((name, index) => new Category
        {
            UserId = user.Id, Name = name, Type = CategoryType.Income, SortOrder = index, CreatedAt = now, UpdatedAt = now,
        }));
        await db.SaveChangesAsync();
        return user.Id;
    }
}
