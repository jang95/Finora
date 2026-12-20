using System.Collections.Concurrent;

namespace Finora.Api.Services.Ai;

// 같은 사용자의 AI 분석이 동시에 두 번 돌지 않게 막는 문 (결정 D38). 진행 중이면 두 번째 요청은 409.
// 버튼을 두 번 누르거나 탭 두 개에서 누르면 비용이 두 번 들고 결과가 서로 덮어쓰기 때문이다.
// ConcurrentDictionary: 여러 요청(스레드)이 동시에 읽고 써도 안전한 Dictionary. TryAdd는 "없을 때만 넣기"를 한 번에 해서
//   두 요청이 동시에 와도 하나만 true를 받는다.
// 서버 메모리에 두므로 앱 하나(우리 노트북 1대)일 때만 맞다. 서버를 여러 대로 늘리면 DB 잠금(advisory lock 등)으로 바꿔야 한다.
// AddSingleton으로 등록한다 (요청마다 새로 만들면 서로를 못 본다)
public class AiGenerationGate
{
    private readonly ConcurrentDictionary<string, byte> _running = new();

    public bool TryEnter(string userId) => _running.TryAdd(userId, 0);

    public void Exit(string userId) => _running.TryRemove(userId, out _);
}
