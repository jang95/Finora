namespace Finora.Api.Data.Entities;

// AI 월간 분석 결과 (계획서 8장 AiMonthlyReports, 결정 D38, D39). 사용자 소유 테이블 → Global Query Filter 적용 (FinoraDbContext)
// 사용자·연·월당 1행. "다시 분석"하면 같은 행을 덮어쓴다.
// AI에 보낸 입력은 저장하지 않는다 — 언제든 가계부에서 다시 계산할 수 있고, 저장하면 금융 데이터 사본이 하나 더 생긴다
//
// 결정 D39부터 분석은 뒤에서(AiGenerationWorker) 만든다. 그래서 한 행이 두 가지를 함께 담는다:
//   1) 마지막 요청의 진행 상태: Status, RequestedAt, ErrorCode, ErrorMessage
//   2) 마지막으로 "성공한" 분석: ResultJson, Model, CreatedAt, 토큰 수 — 다시 분석하는 중이거나 실패해도 지우지 않고 남겨 둔다.
//      한 번도 성공하지 못했으면 null이다
public class AiMonthlyReport
{
    public int Id { get; set; }

    public string UserId { get; set; } = null!;

    public int Year { get; set; }

    public int Month { get; set; }

    // 마지막 요청의 상태. DB에는 "Generating"/"Completed"/"Failed" 글자로 저장한다 (Category.Type과 같은 방식, FinoraDbContext).
    // 숫자(0, 1, 2)보다 DB를 직접 봐도 뜻을 알 수 있고, enum 순서를 바꿔도 기존 값이 다른 뜻이 되지 않는다
    public AiReportStatus Status { get; set; }

    // 마지막으로 분석을 요청한 시각 (UTC)
    public DateTime RequestedAt { get; set; }

    // 실패했을 때만: 화면이 구분하는 짧은 코드(ai_timeout 등)와 화면에 그대로 보여 줄 한국어 문구
    public string? ErrorCode { get; set; }

    public string? ErrorMessage { get; set; }

    // AI가 만든 분석(검사를 통과한 것만)을 JSON 문자열로 저장한다. DB 컬럼은 jsonb (DashboardLayout.LayoutJson 설명 참고)
    // 모양: { "summary": "...", "highlights": [...], "spending": [...], "suggestions": [...] } (AiReportContent)
    public string? ResultJson { get; set; }

    // 실제로 답한 모델 ID (Claude는 거절 시 다른 모델로 넘어가는 기능이 있어 요청한 모델과 다를 수 있다)
    public string? Model { get; set; }

    // 사용한 토큰 수 (비용·속도 확인용)
    public int InputTokens { get; set; }

    public int OutputTokens { get; set; }

    // ResultJson을 만든 시각 (UTC)
    public DateTime? CreatedAt { get; set; }
}

public enum AiReportStatus
{
    Generating,
    Completed,
    Failed,
}
