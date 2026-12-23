using Finora.Api.Auth;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Finora.Api.Services.Ai;

// AI 분석을 뒤에서 하나씩 만드는 작업자 (결정 D39). BackgroundService 설명은 MarketDataRefreshService 참고.
//
// 왜 뒤에서 만드나: 로컬 모델(Ollama, CPU만)은 분석 한 번에 몇 분이 걸린다. 요청 하나로 그만큼 기다리면
//   Tailscale Funnel·모바일 브라우저가 연결을 끊을 수 있다. 그래서 POST는 202(접수)로 바로 끝내고,
//   화면은 GET으로 상태(generating → completed/failed)를 몇 초마다 확인한다.
// 왜 하나씩: CPU에서 모델 두 개를 동시에 돌리면 둘 다 느려지고 메모리(약 8GB씩)가 모자란다. 작업자 하나가 차례대로 처리한다.
//
// 사용자 구분: 작업마다 scope를 새로 만들고, 그 scope의 CurrentUser에 작업의 UserId를 정한다 (CurrentUser.UseBackgroundUser 설명 참고).
//   그러면 같은 scope의 DbContext Global Query Filter·AiInputBuilder·통계 서비스가 그 사용자 데이터만 읽고 쓴다.
public class AiGenerationWorker(
    AiGenerationQueue queue,
    IServiceScopeFactory scopeFactory,
    ILogger<AiGenerationWorker> logger) : BackgroundService
{
    public const string ServerRestartedCode = "server_restarted";
    public const string ServerRestartedMessage = "서버가 다시 시작되어 분석이 중단되었습니다. 다시 분석해 주세요.";

    // StartAsync: 앱이 시작될 때 한 번 불린다. 웹 서버가 요청을 받기 시작하기 전에 끝까지 기다려 준다
    //   (ExecuteAsync는 기다리지 않고 뒤에서 돈다). 그래서 정리 작업을 여기서 하면 새 요청이 만든 "generating" 행을 건드리지 않는다.
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await RecoverInterruptedAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    // 지난번 서버가 꺼질 때 만들던 분석(대기열은 메모리에 있어서 사라졌다)을 실패로 바꾼다. 그대로 두면 화면이 영원히 "만드는 중"이다.
    // 모든 사용자의 행을 봐야 해서 IgnoreQueryFilters를 쓴다 — 상태 칸만 바꾸고 분석 내용은 읽지 않는다.
    // DB에 연결할 수 없어도(테스트의 가짜 DB, 아직 Migration 전) 앱 시작을 막지 않고 로그만 남긴다
    internal async Task RecoverInterruptedAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var count = await db.AiMonthlyReports.IgnoreQueryFilters()
                .Where(r => r.Status == AiReportStatus.Generating)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, AiReportStatus.Failed)
                    .SetProperty(r => r.ErrorCode, ServerRestartedCode)
                    .SetProperty(r => r.ErrorMessage, ServerRestartedMessage), cancellationToken);
            if (count > 0)
                logger.LogWarning("서버 재시작으로 중단된 AI 분석 {Count}건을 실패로 표시했습니다.", count);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("중단된 AI 분석 정리를 건너뜀 ({ExceptionType})", e.GetType().Name);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // await foreach: 대기열에서 작업이 올 때마다 하나씩 꺼낸다. 앞 작업이 끝나야 다음 작업을 꺼내므로 동시에 하나만 돈다
            await foreach (var job in queue.ReadAllAsync(stoppingToken))
                await ProcessAsync(job, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 앱 종료 — 정상. 만들던 분석은 "generating"으로 남고 다음 시작 때 server_restarted로 바뀐다
        }
    }

    // 작업 하나. 어떤 예외가 나도 여기서 잡는다: 한 작업의 실패로 작업자가 죽으면 그 뒤 모든 분석이 영영 "만드는 중"이 된다
    internal async Task ProcessAsync(AiGenerationJob job, CancellationToken stoppingToken)
    {
        try
        {
            // using: 작업이 끝나면 scope와 그 안의 DbContext·CurrentUser를 정리한다
            using var scope = scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<CurrentUser>().UseBackgroundUser(job.UserId);
            var service = scope.ServiceProvider.GetRequiredService<AiReportService>();
            await service.ProcessAsync(job, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw; // 앱 종료 — ExecuteAsync가 받아서 끝낸다
        }
        catch (Exception e)
        {
            // 예외 종류만 남긴다 (메시지에 데이터가 섞일 수 있다)
            logger.LogError("AI 분석 작업 중 예상하지 못한 오류 ({ExceptionType})", e.GetType().Name);
            await MarkFailedAfterCrashAsync(job);
        }
        finally
        {
            // 어떻게 끝나든 "대기·처리 중" 목록에서 뺀다 → 그 뒤에도 행이 generating이면 버려진 것으로 보고 시간 초과 처리된다
            queue.MarkFinished(job);
        }
    }

    // 예상하지 못한 오류로 끝난 작업을 ai_failed로 표시한다 (새 scope — 앞의 DbContext는 오류 상태일 수 있다)
    private async Task MarkFailedAfterCrashAsync(AiGenerationJob job)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<CurrentUser>().UseBackgroundUser(job.UserId);
            await scope.ServiceProvider.GetRequiredService<AiReportService>()
                .MarkFailedAsync(job, AiReportService.FailedCode, AiReportService.FailedMessage, CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogError("AI 분석 실패 표시도 실패 ({ExceptionType})", e.GetType().Name);
        }
    }
}
