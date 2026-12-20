using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Finora.Api.DTOs;

// AI 월간 분석 API (결정 D38). Frontend types/ai.ts와 같은 모양.

// GET /api/ai/status — 화면이 버튼·안내를 고를 때 쓴다
// - Configured: 서버에 API 키가 설정됐는지 (false면 AI 분석 자체가 꺼짐)
// - Consented / ConsentedAt: 이 사용자가 동의했는지, 언제 했는지
// - DailyLimit / UsedToday: 하루 분석 횟수 제한과 오늘 쓴 횟수 (한국 날짜 기준)
// - Provider: "local"(집 서버의 Ollama, 결정 D39) / "anthropic"(Claude API, 결정 D38) — 화면의 동의 안내 문구가 달라진다
// - Generating: 이 사용자의 분석 중 지금 만들어지는 달 (없으면 null, 결정 D39). 다른 달을 보고 있어도 버튼을 막고 "N월 분석 중"을 보여 준다.
//   null도 JSON에 "null"로 넣는다 (AiReportResponse 설명 참고)
public record AiStatusResponse(
    bool Configured,
    bool Consented,
    DateTime? ConsentedAt,
    int DailyLimit,
    int UsedToday,
    string Provider,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] AiGeneratingMonth? Generating);

public record AiGeneratingMonth(int Year, int Month);

// GET/PUT /api/ai/consent
public record AiConsentResponse(bool Enabled, DateTime? ConsentedAt);

// PUT /api/ai/consent 요청. bool?에 [Required]: 값을 빠뜨리면 false로 넘어가지 않고 400이 된다
public record UpdateAiConsentRequest(
    [Required(ErrorMessage = "동의 여부가 없습니다.")]
    bool? Enabled);

// GET/POST /api/ai/reports/{year}/{month} 응답 (결정 D39: 분석은 뒤에서 만들어진다)
// - Status: 마지막 요청의 상태 "generating" | "completed" | "failed"
// - Report / Model / CreatedAt: 마지막으로 "성공한" 분석과 그것을 만든 모델·시각. 다시 분석 중이거나 실패해도 이전 성공 결과는 남는다.
//   한 번도 성공하지 못했으면 셋 다 null
// - RequestedAt: 마지막 요청 시각 (UTC)
// - ErrorCode / ErrorMessage: status가 failed일 때만. ErrorMessage는 화면에 그대로 보여 줄 한국어 문구
// 이 응답은 null도 JSON에 "null"로 넣는다 (Program.cs의 "null이면 빼기" 규칙의 예외).
//   [property: JsonIgnore(Condition = Never)]: record 매개변수에서 만들어지는 "속성"에 붙이는 특성. 화면 타입(report: ... | null)과 맞춘다
public record AiReportResponse(
    int Year,
    int Month,
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] AiReportContent? Report,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Model,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTime? CreatedAt,
    DateTime RequestedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ErrorCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ErrorMessage);

// AI가 만든 분석 (AiReportParser가 검사·정리한 것). DB의 AiMonthlyReports.ResultJson도 이 모양이다
// - Summary ≤ 400자, Highlights ≤ 5개(제목 ≤ 40자, 내용 ≤ 200자), Spending ≤ 5개(카테고리 ≤ 50자, 의견 ≤ 200자), Suggestions ≤ 5개(각 ≤ 150자)
public record AiReportContent(string Summary, List<AiHighlight> Highlights, List<AiSpendingComment> Spending, List<string> Suggestions);

public record AiHighlight(string Title, string Detail);

public record AiSpendingComment(string Category, string Comment);

// ---- AI에 보내는 입력 (GET /api/ai/reports/{year}/{month}/preview 로 그대로 볼 수 있다) ----
// 집계값만 담는다: 거래 메모, 계좌·종목·저금·금융기관 이름, 개별 거래는 넣지 않는다 (사용자 결정, 결정 D38).
// 카테고리 이름(대분류)만 들어간다. 금액은 모두 원(KRW), Backend decimal로 계산한 값이다 (결정 D4)
// - TargetMonth: 분석할 달 "2026-11". IsMonthInProgress: 이번 달이라 아직 끝나지 않았으면 true (오늘까지의 값)
// - Months: 대상 달 포함 최근 6개월 (오래된 달부터)
// - Categories: 대상 달과 직전 달의 대분류별 지출 (금액 큰 순)
// - WeekdayAverages: 대상 달의 요일별 하루 평균 지출 (월~일)
// - Assets: 직전 달 말과 대상 달 말의 계좌·저금·주식(매입금액) 합계 (결정 D36. 오늘 이후 날짜는 없음)
// - Investment: 오늘 기준 보유 주식 평가손익률(%) 합계 하나 (현재가를 아는 종목이 없으면 null)
public record AiInput(
    string TargetMonth,
    bool IsMonthInProgress,
    string Currency,
    List<AiMonthInput> Months,
    AiCategoriesInput Categories,
    List<AiWeekdayInput> WeekdayAverages,
    List<AiAssetPointInput> Assets,
    AiInvestmentInput Investment);

// 한 달: 거래 수(수입+지출), 수입, 지출, 저축률(%, 수입 0이면 null), 그달 저금(입금 + 이자 − 출금, 결정 D24), 저금 후 남은 돈(수입 − 지출 − 저금)
public record AiMonthInput(string Month, int TransactionCount, decimal Income, decimal Expense, decimal? SavingRate, decimal NetSaved, decimal RemainingAfterSaving);

public record AiCategoriesInput(List<AiCategoryAmountInput> TargetMonth, List<AiCategoryAmountInput> PreviousMonth);

// Ratio: 그달 지출 중 비율(%)
public record AiCategoryAmountInput(string Category, decimal Amount, decimal Ratio);

public record AiWeekdayInput(DayOfWeek Weekday, decimal Average);

public record AiAssetPointInput(string Month, DateOnly Date, decimal AccountTotal, decimal SavingTotal, decimal StockCostBasis, decimal Total);

public record AiInvestmentInput(decimal? ReturnRate);
