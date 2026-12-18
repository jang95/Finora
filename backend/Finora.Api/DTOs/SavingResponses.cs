using Finora.Api.Data.Entities;
using Finora.Api.Services;

namespace Finora.Api.DTOs;

// 저금 하나 응답 (목록·등록·수정). 값이 null인 속성은 JSON에서 빠진다 (Program.cs 설정)
// Balance: 현재 금액 = 기존 금액 + 입금 + 이자 − 출금. 저장된 값이 아니라 기록에서 그때그때 계산한다 (Saving 설명 참고)
// Calculation: 예상 이자·세후 수령액·진행률·계획 대비 (SavingCalculation 설명 참고). JSON에서는 "calculation": { … } 안쪽 객체가 된다
public record SavingResponse(
    int Id,
    string Name,
    SavingKind Kind,
    string? BankName,
    decimal? TargetAmount,
    DateOnly StartDate,
    DateOnly? MaturityDate,
    decimal? InterestRate,
    InterestMethod InterestMethod,
    SavingTaxType TaxType,
    bool IsHighIncome,
    bool IsYouthHousing,
    // TaxType·가입일로 계산된 실제 세율(%) (SavingTaxRules)
    decimal TaxRate,
    SavingPaymentType? PaymentType,
    decimal? PlannedAmount,
    SavingStatus Status,
    string? Memo,
    decimal Balance,
    SavingCalculation Calculation);

// 저금 기록 한 건. 이자를 가계부 수입으로도 기록했으면 그 거래의 Id·카테고리가 함께 온다
// 입금·출금에 계좌를 연결했으면 그 계좌의 Id·이름도 온다 (결정 D35)
public record SavingEntryResponse(
    int Id,
    DateOnly Date,
    SavingEntryType Type,
    decimal Amount,
    string? Memo,
    int? TransactionId,
    int? CategoryId,
    string? CategoryName,
    int? AccountId,
    string? AccountName);

// 누적 그래프의 점 하나: 그날 기록을 모두 반영한 뒤의 금액
public record SavingBalancePoint(DateOnly Date, decimal Balance);

// 26주 계획표의 한 주 상태: 납입함 / 밀림(그 주가 지났는데 못 채움) / 이번 주 / 예정
public enum SavingWeekStatus
{
    Paid,
    Missed,
    Current,
    Upcoming,
}

// 26주 계획표의 한 주: 주차(1부터), 넣는 날, 그 주 금액, 그 주까지의 합계, 상태
public record SavingWeek(int Week, DateOnly Date, decimal Amount, decimal Total, SavingWeekStatus Status);

// GET /api/savings/{id} — 저금 + 기록 목록(최신 날짜순) + 날짜별 누적 금액(오래된 날짜순, 기록이 있는 날만)
// - WeeklyPlan: 진행 중인 26주형 적금의 주차별 계획표. 다른 저금은 null
public record SavingDetailResponse(
    SavingResponse Saving, List<SavingEntryResponse> Entries, List<SavingBalancePoint> BalanceHistory, List<SavingWeek>? WeeklyPlan);

// GET /api/savings/summary?from&to — 기간별 저금 합계 (가계부 요약·대시보드 저금 카드, 결정 D24)
// - Deposited / Withdrawn / Interest: 기간 안의 입금·출금·이자 합계. 기존 금액(Opening)은 뺀다 (지난 기간에 모은 돈)
// - NetSaved: 이번 기간 저금 = 입금 + 이자 − 출금. "저금 후 남은 돈" = 가계부 합계 − NetSaved
// - TotalBalance: to 날짜까지의 모든 저금 현재 금액 합계 (기존 금액 포함)
// - ProtectionWarnings: 금융기관별 현재 금액 합계가 예금자보호 한도(1억 원)를 넘는 곳 (금융기관 이름을 적은 저금만)
public record SavingsSummaryResponse(
    DateOnly From,
    DateOnly To,
    decimal Deposited,
    decimal Withdrawn,
    decimal Interest,
    decimal NetSaved,
    decimal TotalBalance,
    List<BankProtectionResponse> ProtectionWarnings);

// Limit: 예금자보호 한도, Excess: 한도를 넘는 금액 (= Balance − Limit)
public record BankProtectionResponse(string BankName, decimal Balance, decimal Limit, decimal Excess);

// GET /api/savings/opening-estimate — 이미 가입한 적금의 기존 금액 추정 (결정 D24)
// - Count: 계산에 쓴 납입 회차 (요청에 없으면 오늘까지 돌아온 회차)
// - TotalCount: 이 상품의 전체 납입 횟수 (정액 12개월이면 12, 26주형이면 26). 화면에서 "총 ○회" 안내와 입력 범위에 쓴다
// - Amount: 그 회차까지 넣은 원금
public record OpeningEstimateResponse(int Count, int TotalCount, decimal Amount);
