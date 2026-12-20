using System.Text.Json;
using Finora.Api.Services.Ai;

namespace Finora.Api.Tests;

// 테스트용 가짜 AI 클라이언트 (결정 D38, D39). 실제 Ollama·Claude API를 부르지 않고 정해 둔 답을 돌려준다.
// 받은 입력(UserContents)을 모아 두어서 "무엇을 보냈는지"를 테스트가 확인할 수 있다
public class FakeAiAnalysisClient : IAiAnalysisClient
{
    // 다음 호출에 돌려줄 답. 기본은 형식이 맞는 정상 분석
    public Func<AiCompletion> Respond { get; set; } = () => Completion(ValidJson("이번 달 요약입니다."));

    // 값이 있으면 이 작업이 끝날 때까지 답을 미룬다 (동시 요청 409 테스트)
    public TaskCompletionSource? Hold { get; set; }

    // 호출이 시작되면 완료된다 (첫 요청이 AI 호출 중인 것을 기다릴 때)
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<string> UserContents { get; } = [];

    public async Task<AiCompletion> CompleteAsync(
        string systemPrompt, string userContent, IReadOnlyDictionary<string, JsonElement> schema, CancellationToken cancellationToken)
    {
        lock (UserContents) UserContents.Add(userContent);
        Started.TrySetResult();
        if (Hold is not null) await Hold.Task.WaitAsync(cancellationToken);
        return Respond();
    }

    public static AiCompletion Completion(string text, string stopReason = "end_turn", string? refusalCategory = null) =>
        new(text, stopReason, refusalCategory, "claude-opus-5-5", 1200, 800);

    public static string ValidJson(string summary) => JsonSerializer.Serialize(new
    {
        summary,
        highlights = new[] { new { title = "지출 감소", detail = "지난달보다 지출이 줄었어요." } },
        spending = new[] { new { category = "식비", comment = "식비 비중이 가장 커요." } },
        suggestions = new[] { "고정 지출을 한 번 점검해 보세요." },
    });
}
