namespace Finora.Api.Data.Entities;

// 고정 지출: 통신비·구독료처럼 매달 같은 금액이 나가는 지출의 "등록 정보" (결정 D40).
// 실제로 나간 돈은 여기가 아니라 가계부 거래(Transaction)에 적힌다. 이 행은 매달 거래를 찍어 내는 틀(양식)이다.
// 사용자 소유 테이블 → Global Query Filter 적용 (FinoraDbContext, Category 설명 참고)
public class FixedExpense
{
    public int Id { get; set; }

    public string UserId { get; set; } = null!;

    public string Name { get; set; } = null!;

    // 매달 나가는 금액. 바꾸면 다음 결제부터 적용된다 (이미 적힌 거래는 그대로)
    public decimal Amount { get; set; }

    // 결제일 1~31. 그달에 없는 날(예: 2월 31일)이면 말일로 계산하지만, 여기에는 고른 숫자를 그대로 둔다.
    // 말일로 바꿔 저장하면 2월을 지난 뒤 31일이 28일로 굳어 버린다 (FixedExpenseSchedule 참고)
    public int PaymentDay { get; set; }

    // 지출 카테고리 (필수). 가계부 거래와 같은 카테고리를 쓴다
    public int CategoryId { get; set; }

    public Category Category { get; set; } = null!;

    // 어느 계좌에서 나가는지 (선택, 거래의 AccountId와 같은 뜻)
    public int? AccountId { get; set; }

    public Account? Account { get; set; }

    // true면 결제일이 주말·공휴일일 때 다음 영업일에 적는다 (은행 자동이체, 결정 D41).
    // false면 휴일에도 그날 적는다 (카드로 결제하는 구독)
    public bool MoveToBusinessDay { get; set; }

    // 사용자가 고른 "시작하는 달"의 1일 (결정 D42). 이 달 전에는 적지 않는다.
    // null이면 고르지 않은 것: 등록한 날 이후 첫 결제일부터 적는다
    public DateOnly? StartMonth { get; set; }

    // 다음에 적을 결제일. 휴일이라 미루기 전 날짜다 (실제로 적는 날은 FixedExpenseSchedule.RecordDate로 계산)
    public DateOnly NextDate { get; set; }

    // 마지막으로 가계부에 적은 결제일 (미루기 전 날짜). 아직 없으면 null.
    // 이미 적은 달에 결제일을 뒤로 바꿔도(5일 → 20일) 같은 달에 한 번 더 적지 않게 하는 데 쓴다
    public DateOnly? LastRecordedDate { get; set; }

    // false = 일시정지. 쉬는 동안의 결제는 적지 않는다
    public bool IsActive { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    // 동시 수정 확인용 버전. PostgreSQL이 행마다 갖고 있는 숨은 값(xmin)이라 행이 바뀔 때마다 저절로 달라진다.
    // 낙관적 동시성(optimistic concurrency): 읽을 때의 버전과 저장할 때의 버전이 다르면 저장을 거절한다.
    // 자동 기록과 사용자의 수정이 겹쳤을 때, 옛 날짜로 덮어써서 같은 결제를 두 번 적는 일을 막는다
    public uint Version { get; set; }
}
