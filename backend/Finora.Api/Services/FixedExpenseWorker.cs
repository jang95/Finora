using Finora.Api.Auth;
using Finora.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Finora.Api.Services;

// 고정 지출 자동 기록 (결정 D40). 서버가 시작되고 1분 뒤 한 번, 그 뒤로 1시간마다 결제일이 된 항목이 있는지 확인한다.
// BackgroundService와 scope 설명은 MarketDataRefreshService 참고.
// 설정 FixedExpenses:RecordEnabled = false면 끈다 (테스트 서버용. 기본은 켜짐)
public class FixedExpenseWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<FixedExpenseWorker> logger) : BackgroundService
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("FixedExpenses:RecordEnabled", true)) return;

        try
        {
            await Task.Delay(StartDelay, time, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 앱 종료 — 정상
        }
    }

    // 한 번 확인·기록. 예외는 로그만 남긴다 (한 번 실패로 작업자가 죽지 않게)
    public async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            foreach (var userId in await DueUserIdsAsync(stoppingToken))
                await RecordForUserAsync(userId, stoppingToken);
        }
        catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            logger.LogError(e, "고정 지출 확인 중 오류. 1시간 뒤 다시 시도합니다.");
        }
    }

    // 결제일이 된 항목이 있는 사용자 Id 목록.
    // IgnoreQueryFilters: 아직 "누구"인지 정하기 전이라 필터를 끄고 모든 사용자를 본다. 이 조회는 사용자 Id만 꺼내고,
    // 실제 읽기·쓰기는 아래에서 사용자를 정한 뒤 필터가 켜진 상태로 한다
    private async Task<List<string>> DueUserIdsAsync(CancellationToken stoppingToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        var today = KoreaTime.Today(time);
        return await db.FixedExpenses.IgnoreQueryFilters()
            .Where(f => f.IsActive && f.NextDate <= today)
            .Select(f => f.UserId)
            .Distinct()
            .ToListAsync(stoppingToken);
    }

    // 사용자마다 scope를 새로 만든다 → CurrentUser와 DbContext가 섞이지 않는다.
    // 한 사용자에서 오류가 나도 다음 사용자는 계속 처리한다
    private async Task RecordForUserAsync(string userId, CancellationToken stoppingToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<CurrentUser>().UseBackgroundUser(userId);
            var count = await scope.ServiceProvider.GetRequiredService<FixedExpenseRecorder>().RecordDueAsync(stoppingToken);
            if (count > 0) logger.LogInformation("고정 지출 {Count}건을 가계부에 적었습니다.", count);
        }
        catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            logger.LogError(e, "한 사용자의 고정 지출을 적는 중 오류. 1시간 뒤 다시 시도합니다.");
        }
    }
}
