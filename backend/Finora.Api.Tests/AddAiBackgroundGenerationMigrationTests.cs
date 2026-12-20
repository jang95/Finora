using Finora.Api.Auth;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Testcontainers.PostgreSql;

namespace Finora.Api.Tests;

// Migration AddAiBackgroundGeneration이 기존 분석 행을 "completed, 요청 시각 = 만든 시각"으로 채우는지 확인한다 (결정 D39).
// 방식은 AddSavingsMigrationTests 설명 참고 (이전 Migration까지 적용 → 기존 데이터 넣기 → 새 Migration 적용)
public class AddAiBackgroundGenerationMigrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18").Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task ExistingReports_BecomeCompleted_WithRequestedAtFromCreatedAt()
    {
        await using var db = CreateDb();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("AddAiReports");

        var userId = await db.InsertUserWithOriginalColumnsAsync();
        var createdAt = new DateTime(2026, 12, 20, 9, 30, 0, DateTimeKind.Utc);
        // 예전 구조(결과 칸 필수)의 분석 행 하나
        await db.Database.ExecuteSqlAsync($$"""
            INSERT INTO "AiMonthlyReports" ("UserId", "Year", "Month", "ResultJson", "Model", "InputTokens", "OutputTokens", "CreatedAt")
            VALUES ({{userId}}, 2026, 11, '{"summary":"요약","highlights":[],"spending":[],"suggestions":[]}'::jsonb, 'claude-opus-5-5', 1, 2, {{createdAt}})
            """);

        await migrator.MigrateAsync("AddAiBackgroundGeneration");

        await using var check = CreateDb();
        var report = await check.AiMonthlyReports.IgnoreQueryFilters().SingleAsync(r => r.UserId == userId);
        Assert.Equal(AiReportStatus.Completed, report.Status);
        Assert.Equal(createdAt, report.RequestedAt);
        Assert.Equal(createdAt, report.CreatedAt);
        Assert.Null(report.ErrorCode);
        Assert.NotNull(report.ResultJson);
    }

    private FinoraDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<FinoraDbContext>()
            .UseNpgsql(_postgres.GetConnectionString())
            .Options;
        return new FinoraDbContext(options, new CurrentUser(new HttpContextAccessor()));
    }
}
