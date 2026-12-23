namespace Finora.Api.Data.Entities;

// 계좌 종류 (결정 D30). 예금·적금은 저금(Saving)에서 관리하므로 여기에 없다 (같은 돈을 두 번 적지 않게)
// Brokerage(증권): 주식 종목을 담는 계좌 (결정 D31). 잔액 = 예수금(주식을 사고 남은 현금)
// DB에는 이름 문자열로 저장하므로(FinoraDbContext의 HasConversion<string>) 새 값을 끝에 더해도 Migration이 필요 없다
public enum AccountType
{
    Cash,
    Bank,
    Other,
    Brokerage,
}

// 계좌 하나: 은행 통장, 현금 지갑 등 (계획서 8장 Accounts, 결정 D30). 사용자 소유 테이블 → Global Query Filter 적용
// 현재 잔액은 컬럼으로 저장하지 않고 "기준 금액 + 기준일부터의 거래"로 계산한다 (저금의 현재 금액과 같은 방식).
public class Account
{
    public int Id { get; set; }

    public string UserId { get; set; } = null!;

    public string Name { get; set; } = null!;

    public AccountType Type { get; set; }

    // 기준 금액: 기준일(OpeningDate)이 시작될 때 이 계좌에 있던 돈. 마이너스 통장이면 음수일 수 있다
    public decimal OpeningBalance { get; set; }

    // 기준일. 이 날짜보다 앞선 거래는 이미 기준 금액에 들어 있다고 보고 잔액 계산에서 뺀다
    public DateOnly OpeningDate { get; set; }

    // false면 더 이상 쓰지 않는 계좌. 지우면 옛 거래의 계좌 정보가 사라지므로 숨기기만 한다
    public bool IsActive { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}
