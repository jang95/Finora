using System.Text.Json;

namespace Finora.Api.Services.Ai;

// 외부 AI 호출의 경계(interface, 결정 D38).
// AiReportService는 이 interface만 알고, 실제 호출 코드는 구현 클래스에만 둔다:
//   OllamaAiAnalysisClient(집 서버의 로컬 모델, 기본, 결정 D39) / AnthropicAiAnalysisClient(Claude API).
//   어느 쪽을 쓸지는 설정 Ai:Provider로 고른다 (Program.cs)
// 테스트는 이 interface의 가짜 구현(FakeAiAnalysisClient)을 DI에 끼워서 실제 API를 절대 부르지 않는다.
// (C#의 interface = TypeScript의 interface처럼 "이런 메서드가 있다"는 약속만 적은 타입. 구현은 클래스가 한다)
public interface IAiAnalysisClient
{
    // systemPrompt: AI의 역할·규칙, userContent: 보낼 데이터(집계 JSON), schema: 답의 JSON 모양
    // 네트워크·인증·한도 오류는 AiClientException으로 던진다. 거절(refusal)·길이 초과는 예외가 아니라 결과의 StopReason으로 돌려준다
    Task<AiCompletion> CompleteAsync(string systemPrompt, string userContent, IReadOnlyDictionary<string, JsonElement> schema, CancellationToken cancellationToken);
}

// AI 응답에서 Finora가 쓰는 부분만 뽑은 값
// - Text: 텍스트 블록을 이어 붙인 것 (구조화 출력이라 JSON 문자열이어야 한다. 검사는 AiReportParser)
// - StopReason: "end_turn"(정상), "max_tokens"(길이 초과), "refusal"(거절) 등
// - RefusalCategory: 거절이면 그 분류 (로그용. 거절 설명 문장은 남기지 않는다)
public record AiCompletion(string Text, string? StopReason, string? RefusalCategory, string Model, int InputTokens, int OutputTokens);

// AI 호출 실패 종류 → 화면 문구·HTTP 상태를 고르는 데 쓴다 (AiReportService)
public enum AiClientFailure
{
    Busy,          // 요청 한도(429)·과부하(529) — 잠시 후 다시
    Unauthorized,  // 키가 틀림·만료 — 관리자 설정 문제
    Timeout,       // 시간 초과
    Unavailable,   // 5xx·네트워크·그 밖의 API 오류 (Claude API — 잠시 후 다시)
    Unreachable,   // 로컬 AI 서버(Ollama)가 꺼짐·모델 없음·서버 오류 — 관리자가 서버를 봐야 한다 (결정 D39)
}

public class AiClientException(AiClientFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public AiClientFailure Failure { get; } = failure;
}
