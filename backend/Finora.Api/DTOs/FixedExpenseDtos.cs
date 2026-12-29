using System.ComponentModel.DataAnnotations;

namespace Finora.Api.DTOs;

// 고정 지출 등록·수정 요청 (POST/PUT /api/fixed-expenses, 결정 D40). UserId는 받지 않는다 (인증 정보에서 정한다)
// 값 타입에 ?를 붙인 이유는 CreateCategoryRequest 설명 참고
// MoveToBusinessDay: 결제일이 휴일이면 다음 영업일에 적을지 (결정 D41). 비우면 false
// StartMonth: 시작하는 달 (결정 D42). 그 달의 아무 날짜나 보내면 된다 ("2026-12-01"). 등록할 때만 쓰고 수정할 때는 무시한다.
//   이번 달을 골랐는데 결제일이 이미 지났으면 그 결제도 바로 적는다. 비우면 등록한 날 이후 첫 결제일부터
// IsActive: 비우면 등록은 진행 중(true), 수정은 지금 값 그대로
public record SaveFixedExpenseRequest(
    [Required(ErrorMessage = "이름을 입력하세요.")]
    [MaxLength(50, ErrorMessage = "이름은 50자까지 입력할 수 있습니다.")]
    string Name,
    [Required(ErrorMessage = "금액을 입력하세요.")]
    decimal? Amount,
    [Required(ErrorMessage = "결제일을 선택하세요.")]
    [Range(1, 31, ErrorMessage = "결제일은 1일부터 31일까지 선택할 수 있습니다.")]
    int? PaymentDay,
    [Required(ErrorMessage = "카테고리를 선택하세요.")]
    int? CategoryId,
    int? AccountId = null,
    bool? IsActive = null,
    bool MoveToBusinessDay = false,
    DateOnly? StartMonth = null);

// NextDate: 다음에 가계부에 적을 날짜 (휴일이라 미뤄졌으면 미룬 날짜). 일시정지 중이면 없다 (null인 속성은 JSON에서 빠진다)
public record FixedExpenseResponse(
    int Id,
    string Name,
    decimal Amount,
    int PaymentDay,
    int CategoryId,
    string CategoryName,
    int? AccountId,
    string? AccountName,
    bool MoveToBusinessDay,
    bool IsActive,
    DateOnly? NextDate);

// 목록 (GET /api/fixed-expenses). MonthlyTotal: 진행 중인 항목의 한 달 합계 (일시정지는 뺀다)
public record FixedExpenseListResponse(decimal MonthlyTotal, List<FixedExpenseResponse> Items);

// 대시보드 카드 (GET /api/fixed-expenses/upcoming). 진행 중인 항목이 없으면 Upcoming이 빈 목록이다
// - RemainingTotal / RemainingCount: 이번 달(한국 날짜)에 아직 적지 않은 결제의 합계와 건수
// - Upcoming: 가까운 순서로 최대 3건. 이번 달이 끝나가면 다음 달 결제도 들어간다
public record FixedExpenseUpcomingResponse(decimal RemainingTotal, int RemainingCount, List<UpcomingPaymentResponse> Upcoming);

public record UpcomingPaymentResponse(int FixedExpenseId, string Name, decimal Amount, DateOnly Date);
