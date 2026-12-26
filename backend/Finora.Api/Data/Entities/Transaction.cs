namespace Finora.Api.Data.Entities;

// 거래 종류. DB와 JSON에는 "Income"/"Expense"/"Transfer" 문자열로 주고받는다.
// Transfer(내 계좌 간 이체): 보내는 계좌(AccountId)에서 받는 계좌(ToAccountId)로 돈을 옮긴다. 수입도 지출도 아니다 (결정 D34)
public enum TransactionType
{
    Income,
    Expense,
    Transfer,
}

// 가계부 거래 한 건 (계획서 8장 Transactions). 사용자 소유 테이블 → Global Query Filter 적용 (FinoraDbContext)
public class Transaction
{
    public int Id { get; set; }

    public string UserId { get; set; } = null!;

    // 거래일. 시간 없이 날짜만 (한국 기준 날짜) → PostgreSQL date. DateOnly = 날짜만 담는 .NET 타입
    public DateOnly Date { get; set; }

    public TransactionType Type { get; set; }

    // 수입/지출은 카테고리가 있다. (이체는 없음 — 그래서 null 허용)
    public int? CategoryId { get; set; }

    // 탐색 속성(navigation): 조회할 때 t.Category.Name처럼 연결된 카테고리를 따라갈 수 있다. EF Core가 JOIN으로 바꿔 준다.
    public Category? Category { get; set; }

    // 어느 계좌에서 나갔는지/들어왔는지 (선택). 비어 있으면 "계좌 미지정"이고 어느 계좌의 잔액에도 반영되지 않는다 (결정 D16, D30)
    public int? AccountId { get; set; }

    public Account? Account { get; set; }

    // 이체의 받는 계좌. 이체에만 있고(필수) 수입·지출은 항상 null이다. 이체에서 AccountId는 "보내는 계좌"가 된다 (결정 D34)
    public int? ToAccountId { get; set; }

    public Account? ToAccount { get; set; }

    // 금액은 항상 양수. 수입/지출 구분은 Type으로 한다. decimal → PostgreSQL numeric(18,2) (결정 D4, 계획서 8장)
    public decimal Amount { get; set; }

    public string? Memo { get; set; }

    // 고정 지출이 자동으로 적은 거래면 그 고정 지출의 Id (결정 D40). 직접 적은 거래는 null
    public int? FixedExpenseId { get; set; }

    public FixedExpense? FixedExpense { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}
