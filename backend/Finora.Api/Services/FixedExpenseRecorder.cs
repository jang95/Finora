using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Finora.Api.Services;

// 결제일이 된 고정 지출을 가계부 지출 거래로 적는다 (결정 D40).
// 현재 사용자 한 명의 것만 처리한다: db.FixedExpenses에 Global Query Filter가 걸려 있고,
// FixedExpenseWorker가 사용자마다 scope를 새로 만들어 UseBackgroundUser로 누구인지 정해 준다 (CurrentUser 설명 참고)
public class FixedExpenseRecorder(FinoraDbContext db, TimeProvider time, ILogger<FixedExpenseRecorder> logger)
{
    // 적은 거래 수를 돌려준다. 여러 번 불러도 같은 결제를 두 번 적지 않는다
    public async Task<int> RecordDueAsync(CancellationToken cancellationToken)
    {
        var today = KoreaTime.Today(time);
        var dueIds = await db.FixedExpenses
            .Where(f => f.IsActive && f.NextDate <= today)
            .OrderBy(f => f.NextDate).ThenBy(f => f.Id)
            .Select(f => f.Id)
            .ToListAsync(cancellationToken);

        var count = 0;
        foreach (var id in dueIds)
        {
            // 항목마다 따로 저장한다. 하나가 실패해도 나머지는 적히고, 실패한 것은 NextDate가 그대로라 다음 확인 때 다시 시도한다
            try
            {
                count += await RecordOneAsync(id, today, cancellationToken);
            }
            catch (DbUpdateException e) // 동시에 수정된 경우(DbUpdateConcurrencyException)도 여기에 포함된다
            {
                // 이름·금액은 개인 금융 정보라 로그에 남기지 않는다
                logger.LogWarning(e, "고정 지출 {FixedExpenseId}을(를) 적지 못했습니다. 다음 확인 때 다시 시도합니다.", id);
            }
            // 저장에 실패한 거래가 DbContext에 남아 있으면 다음 항목을 저장할 때 또 저장하려고 한다 → 매번 비운다
            db.ChangeTracker.Clear();
        }
        return count;
    }

    private async Task<int> RecordOneAsync(int id, DateOnly today, CancellationToken cancellationToken)
    {
        // 목록을 읽은 뒤 사용자가 지우거나 멈췄을 수 있어 다시 확인한다
        var fixedExpense = await db.FixedExpenses.FirstOrDefaultAsync(f => f.Id == id && f.IsActive, cancellationToken);
        if (fixedExpense is null) return 0;

        var count = AddDueTransactions(db, fixedExpense, until: today);

        // [트랜잭션] SaveChangesAsync 한 번에 들어간 변경은 모두 성공하거나 모두 취소된다.
        // 거래 추가와 다음 날짜 이동이 함께 저장되므로, 도중에 서버가 꺼져도 "거래만 생기고 날짜는 그대로"가 되어 두 번 적히는 일이 없다
        await db.SaveChangesAsync(cancellationToken);
        return count;
    }

    // 기록일이 until까지인 결제를 거래로 추가하고 다음 결제일을 옮긴다. 저장(SaveChanges)은 부르는 쪽이 한다.
    // FixedExpenseService도 부른다: 등록할 때 이미 지난 이번 달 결제를 적고, 수정할 때 밀린 결제를 옛 값으로 먼저 적는다
    internal static int AddDueTransactions(FinoraDbContext db, FixedExpense fixedExpense, DateOnly until)
    {
        var count = 0;
        var now = DateTime.UtcNow;
        // while: 서버가 여러 달 꺼져 있었으면 밀린 달을 원래 결제 날짜로 하나씩 채운다
        // 휴일이라 미뤄진 결제는 기록일(다음 영업일)이 될 때까지 기다린다 (결정 D41)
        while (FixedExpenseSchedule.RecordDate(fixedExpense.NextDate, fixedExpense.MoveToBusinessDay) is var recordDate && recordDate <= until)
        {
            db.Transactions.Add(new Transaction
            {
                UserId = fixedExpense.UserId,
                Date = recordDate,
                Type = TransactionType.Expense,
                CategoryId = fixedExpense.CategoryId,
                AccountId = fixedExpense.AccountId,
                Amount = fixedExpense.Amount,
                Memo = fixedExpense.Name,
                // Id 대신 객체를 연결한다: 등록과 함께 적을 때는 고정 지출의 Id가 아직 없다(DB가 저장할 때 정한다).
                // 탐색 속성으로 이어 두면 EF Core가 고정 지출을 먼저 저장하고 그 Id를 FixedExpenseId에 넣어 준다
                FixedExpense = fixedExpense,
                CreatedAt = now,
                UpdatedAt = now,
            });
            fixedExpense.LastRecordedDate = fixedExpense.NextDate;
            fixedExpense.NextDate = FixedExpenseSchedule.Following(fixedExpense.NextDate, fixedExpense.PaymentDay);
            count++;
        }
        return count;
    }
}
