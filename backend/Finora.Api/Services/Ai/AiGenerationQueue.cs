using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Finora.Api.Services.Ai;

// 뒤에서 만들 AI 분석 작업 하나: 누가(UserId) 어느 달을, 언제 요청했나(RequestedAt) (결정 D39).
// UserId는 요청의 인증 Cookie에서 꺼낸 값이다 (AiReportService.RequestAsync). 요청 Body/URL 값이 아니다.
// RequestedAt은 이 작업이 만든 DB 행의 RequestedAt과 같다. 저장할 때 두 값이 같을 때만 쓴다 —
//   그사이 동의를 껐다 켜고 다시 요청했거나(새 행), 시간 초과로 실패 처리됐으면 이 작업은 "지난 작업"이라 결과를 버린다
public record AiGenerationJob(string UserId, int Year, int Month, DateTime RequestedAt);

// AI 분석 작업 대기열 (결정 D39). POST 요청은 작업을 여기에 넣고 바로 202로 끝나고, AiGenerationWorker가 하나씩 꺼내 처리한다.
//
// Channel<T>(System.Threading.Channels): 여러 스레드가 안전하게 쓰는 "생산자 → 소비자" 줄(큐).
//   Writer.TryWrite로 넣고, Reader.ReadAllAsync로 하나씩 꺼낸다. 꺼낼 것이 없으면 스레드를 붙잡지 않고 다음 작업이 올 때까지 기다린다.
//   (TypeScript로 치면 "push할 때마다 기다리던 쪽의 Promise가 풀리는 배열")
// Unbounded: 크기 제한 없음. 사용자가 10명 이하이고 한 사람당 동시에 하나만 들어오므로(진행 중이면 409) 넘칠 일이 없다.
// SingleReader: 꺼내는 쪽은 작업자 하나뿐이라고 알려 주면 Channel이 더 가볍게 동작한다.
//
// 서버 메모리에만 있으므로 서버가 다시 시작되면 대기 중인 작업은 사라진다.
//   → 그 행은 DB에 "generating"으로 남고, 작업자가 시작할 때 server_restarted 실패로 바꾼다 (AiGenerationWorker.StartAsync)
// AddSingleton으로 등록한다 (요청과 작업자가 같은 줄을 봐야 한다)
public class AiGenerationQueue
{
    private readonly Channel<AiGenerationJob> _channel =
        Channel.CreateUnbounded<AiGenerationJob>(new UnboundedChannelOptions { SingleReader = true });

    // 대기 중이거나 처리 중인 작업 목록. 오래된 "generating"이 정말 버려진 것인지(작업이 없는지) 가릴 때 쓴다 (AiReportService.ExpireStaleAsync).
    // 다른 사용자 작업 뒤에서 오래 기다리는 작업을 시간 초과로 잘못 처리하지 않게 한다.
    // ConcurrentDictionary: 요청(넣기)과 작업자(빼기)가 동시에 써도 안전한 Dictionary (값은 쓰지 않아 byte). record는 값이 같으면 같은 키다
    private readonly ConcurrentDictionary<AiGenerationJob, byte> _active = new();

    public void Enqueue(AiGenerationJob job)
    {
        _active[job] = 0;
        // Unbounded Channel은 닫지(Complete) 않는 한 항상 true다
        if (!_channel.Writer.TryWrite(job))
        {
            _active.TryRemove(job, out _);
            throw new InvalidOperationException("AI 분석 대기열에 넣지 못했습니다.");
        }
    }

    // 작업자가 작업 하나를 끝냈을 때 (성공·실패·예외 모두)
    public void MarkFinished(AiGenerationJob job) => _active.TryRemove(job, out _);

    // 이 작업이 아직 대기 중이거나 처리 중인지
    public bool IsActive(AiGenerationJob job) => _active.ContainsKey(job);

    public IAsyncEnumerable<AiGenerationJob> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}
