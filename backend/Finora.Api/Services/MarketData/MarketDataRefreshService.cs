using Microsoft.Extensions.Options;

namespace Finora.Api.Services.MarketData;

// 시세 자동 갱신 (결정 D37). 서버가 시작되고 1분 뒤 한 번, 그 뒤로 1시간마다 "갱신할 때인지" 확인한다.
// 실제로 외부 API를 부르는 것은 하루 한두 번뿐이다 (MarketDataSchedule이 정한다).
//
// BackgroundService: 웹 요청과 상관없이 서버가 켜져 있는 동안 뒤에서 계속 도는 작업.
//   Program.cs의 AddHostedService<MarketDataRefreshService>()로 등록하면 앱이 시작될 때 ExecuteAsync를 부르고,
//   앱이 끝날 때 stoppingToken을 "취소됨"으로 바꿔 알려 준다 (그때 반복을 멈춘다).
//   이 객체는 앱 전체에 하나(Singleton)라서, 요청마다 새로 만드는 DbContext(Scoped)를 생성자로 받을 수 없다.
//   → 확인할 때마다 scope를 새로 만들어 그 안에서 MarketDataRefresher(DbContext 포함)를 꺼낸다 (InviteCommand와 같은 방식).
public class MarketDataRefreshService(
    IServiceScopeFactory scopeFactory,
    IOptions<MarketDataOptions> options,
    TimeProvider time,
    ILogger<MarketDataRefreshService> logger) : BackgroundService
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.RefreshEnabled)
        {
            logger.LogInformation("시세 자동 갱신이 꺼져 있습니다 (MarketData:RefreshEnabled = false).");
            return;
        }
        // 키가 없다는 안내는 시작할 때 한 번만 남긴다 (1시간마다 같은 줄이 쌓이지 않게). 키 값 자체는 절대 로그에 쓰지 않는다
        if (!settings.HasDataGoKrKey)
            logger.LogInformation("공공데이터포털 인증키(MarketData:DataGoKrServiceKey)가 없어 주식 시세 자동 갱신을 하지 않습니다. 현재가는 직접 입력합니다.");
        if (!settings.HasKoreaEximKey)
            logger.LogInformation("수출입은행 인증키(MarketData:KoreaEximAuthKey)가 없어 환율 자동 갱신을 하지 않습니다.");
        if (!settings.HasDataGoKrKey && !settings.HasKoreaEximKey) return;

        try
        {
            // Task.Delay에 TimeProvider를 넘기면 테스트의 가짜 시계로도 기다림을 흉내 낼 수 있다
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

    // 한 번 확인·갱신. 어떤 예외가 나도 여기서 잡아 로그만 남긴다: 한 번 실패로 서비스가 죽으면 다음 갱신도 영영 없다
    public async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            // using: 이번 확인이 끝나면 scope와 그 안의 DbContext를 정리한다
            using var scope = scopeFactory.CreateScope();
            var refresher = scope.ServiceProvider.GetRequiredService<MarketDataRefresher>();
            await refresher.RefreshAsync(force: false, stoppingToken);
        }
        catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            logger.LogError(e, "시세 자동 갱신 중 오류. 1시간 뒤 다시 시도합니다.");
        }
    }
}
