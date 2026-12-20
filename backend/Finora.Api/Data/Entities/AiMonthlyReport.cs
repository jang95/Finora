namespace Finora.Api.Data.Entities;

// AI 월간 분석 결과 (계획서 8장 AiMonthlyReports, 결정 D38). 사용자 소유 테이블 → Global Query Filter 적용 (FinoraDbContext)
// 사용자·연·월당 1행. "다시 분석"하면 같은 행을 덮어쓴다.
// AI에 보낸 입력은 저장하지 않는다 — 언제든 가계부에서 다시 계산할 수 있고, 저장하면 금융 데이터 사본이 하나 더 생긴다
public class AiMonthlyReport
{
    public int Id { get; set; }

    public string UserId { get; set; } = null!;

    public int Year { get; set; }

    public int Month { get; set; }

    // AI가 만든 분석(검사를 통과한 것만)을 JSON 문자열로 저장한다. DB 컬럼은 jsonb (DashboardLayout.LayoutJson 설명 참고)
    // 모양: { "summary": "...", "highlights": [...], "spending": [...], "suggestions": [...] } (AiReportContent)
    public string ResultJson { get; set; } = null!;

    // 실제로 답한 모델 ID. 거절 시 다른 모델로 넘어가는 기능(fallback)을 켜 두어서 요청한 모델과 다를 수 있다
    public string Model { get; set; } = null!;

    // 사용한 토큰 수 (비용 확인용)
    public int InputTokens { get; set; }

    public int OutputTokens { get; set; }

    public DateTime CreatedAt { get; set; }
}
