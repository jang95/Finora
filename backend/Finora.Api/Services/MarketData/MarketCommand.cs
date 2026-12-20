namespace Finora.Api.Services.MarketData;

// 시세 수동 갱신 명령어 (결정 D37). 자동 갱신 시간을 기다리지 않고 지금 받는다.
//   개발: dotnet run --project Finora.Api -- market refresh
//   운영: docker compose -f compose.prod.yaml run --rm api market refresh
// 웹 서버를 띄우지 않고 이 일만 하고 끝난다 (InviteCommand와 같은 명령어 모드)
public static class MarketCommand
{
    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        if (args is not ["market", "refresh"])
        {
            Console.WriteLine("사용법: dotnet run --project Finora.Api -- market refresh");
            return 1;
        }

        MarketDataRefresher.Report report;
        try
        {
            using var scope = services.CreateScope();
            var refresher = scope.ServiceProvider.GetRequiredService<MarketDataRefresher>();
            report = await refresher.RefreshAsync(force: true, CancellationToken.None);
        }
        catch (Exception e)
        {
            // DB 연결 실패 등. 긴 스택 대신 짧은 이유만 보여주고 실패 종료 코드로 끝낸다 (예외 문구에 인증키는 들어가지 않는다)
            Console.WriteLine($"시세 갱신 실패: {e.GetType().Name} — {e.Message}");
            return 1;
        }

        Console.WriteLine($"주식: [{report.Stocks.Status}] {report.Stocks.Message}");
        Console.WriteLine($"환율: [{report.ExchangeRates.Status}] {report.ExchangeRates.Message}");
        // 하나라도 실패했으면 0이 아닌 종료 코드
        return report.Stocks.Status == "Failed" || report.ExchangeRates.Status == "Failed" ? 1 : 0;
    }
}
