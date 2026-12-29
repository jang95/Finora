using Finora.Api.Auth;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Finora.Api.DTOs;
using Microsoft.EntityFrameworkCore;

namespace Finora.Api.Services;

// 고정 지출 등록·수정·삭제 (결정 D40).
// db.FixedExpenses는 Global Query Filter로 항상 "현재 사용자 것"만 보인다 → 다른 사람의 Id는 404가 된다.
public class FixedExpenseService(FinoraDbContext db, CurrentUser currentUser, TimeProvider time)
{
    private const string ChangedMessage = "그 사이 고정 지출이 바뀌었습니다. 새로고침한 뒤 다시 시도하세요.";

    // 목록: 진행 중인 것 먼저, 그 안에서는 다음 결제가 가까운 순서
    public async Task<FixedExpenseListResponse> GetAllAsync(CancellationToken cancellationToken)
    {
        // 기록일(휴일이면 미룬 날)은 SQL로 바꿀 수 없는 C# 계산이라, 가져온 뒤 C#에서 정렬한다 (한 사람의 항목은 많아야 수십 개)
        var items = (await ToResponses(db.FixedExpenses).ToListAsync(cancellationToken))
            .OrderByDescending(f => f.IsActive).ThenBy(f => f.NextDate).ThenBy(f => f.Id)
            .ToList();
        return new FixedExpenseListResponse(items.Where(f => f.IsActive).Sum(f => f.Amount), items);
    }

    // 대시보드 카드: 이번 달에 아직 적지 않은 결제 합계 + 다가오는 결제 3건
    public async Task<FixedExpenseUpcomingResponse> GetUpcomingAsync(CancellationToken cancellationToken)
    {
        // AsNoTracking: 읽기만 할 때 EF Core가 변경을 추적하지 않게 해서 가볍게 읽는다
        var active = await db.FixedExpenses.AsNoTracking().Where(f => f.IsActive).ToListAsync(cancellationToken);
        var today = KoreaTime.Today(time);
        var nextMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(1);

        var payments = new List<UpcomingPaymentResponse>();
        foreach (var f in active)
        {
            // 항목마다 다음 결제 하나 + 이번 달에 더 남은 결제.
            // 지난달 말일 결제가 휴일이라 이번 달로 밀리면 한 달에 두 번 적힐 수 있어서 반복한다
            var paymentDate = f.NextDate;
            do
            {
                payments.Add(new UpcomingPaymentResponse(f.Id, f.Name, f.Amount, FixedExpenseSchedule.RecordDate(paymentDate, f.MoveToBusinessDay)));
                paymentDate = FixedExpenseSchedule.Following(paymentDate, f.PaymentDay);
            } while (FixedExpenseSchedule.RecordDate(paymentDate, f.MoveToBusinessDay) < nextMonth);
        }

        var remaining = payments.Where(p => p.Date < nextMonth).ToList();
        return new FixedExpenseUpcomingResponse(
            remaining.Sum(p => p.Amount), remaining.Count,
            payments.OrderBy(p => p.Date).ThenBy(p => p.FixedExpenseId).Take(3).ToList());
    }

    public async Task<ServiceResult<FixedExpenseResponse>> CreateAsync(SaveFixedExpenseRequest request, CancellationToken cancellationToken)
    {
        if (await ValidateAsync(request, current: null, cancellationToken) is { } error)
            return ServiceResult<FixedExpenseResponse>.Invalid(error.Field, error.Message);

        var now = DateTime.UtcNow;
        var today = KoreaTime.Today(time);
        var paymentDay = request.PaymentDay!.Value;
        // DateOnly?에 함수를 쓸 때: 값이 있으면 그 달 1일로, 없으면 null 그대로
        DateOnly? startMonth = request.StartMonth is { } start ? FixedExpenseSchedule.FirstDay(start) : null;
        var fixedExpense = new FixedExpense
        {
            // 소유자는 요청 값이 아니라 인증 정보에서 정한다. (CLAUDE.md 규칙)
            UserId = currentUser.Id ?? throw new InvalidOperationException("로그인한 사용자가 없습니다."),
            PaymentDay = paymentDay,
            StartMonth = startMonth,
            // 시작하는 달을 골랐으면 이미 지났더라도 그 달 결제일부터 (결정 D42)
            NextDate = startMonth is { } first
                ? FixedExpenseSchedule.DateIn(first.Year, first.Month, paymentDay)
                : FixedExpenseSchedule.Next(today, paymentDay, request.MoveToBusinessDay, lastRecorded: null),
            IsActive = request.IsActive ?? true,
            CreatedAt = now,
        };
        Apply(fixedExpense, request, now);
        db.FixedExpenses.Add(fixedExpense);
        // 이번 달부터를 골랐는데 결제일이 지났으면 자동 기록을 기다리지 않고 바로 적는다 (등록과 한 트랜잭션).
        // 오늘 결제는 작업자가 적는다: 그 전에 오타를 고칠 수 있게 (UpdateAsync 설명 참고)
        if (fixedExpense.IsActive) FixedExpenseRecorder.AddDueTransactions(db, fixedExpense, until: today.AddDays(-1));
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult<FixedExpenseResponse>.Ok(await GetResponseAsync(fixedExpense.Id, cancellationToken));
    }

    public async Task<ServiceResult<FixedExpenseResponse>> UpdateAsync(int id, SaveFixedExpenseRequest request, CancellationToken cancellationToken)
    {
        // 먼저 "내 것인지" 확인한다 (TransactionService.UpdateAsync와 같은 순서)
        var fixedExpense = await db.FixedExpenses.FirstOrDefaultAsync(f => f.Id == id, cancellationToken);
        if (fixedExpense is null) return ServiceResult<FixedExpenseResponse>.NotFound();
        if (await ValidateAsync(request, fixedExpense, cancellationToken) is { } error)
            return ServiceResult<FixedExpenseResponse>.Invalid(error.Field, error.Message);

        var today = KoreaTime.Today(time);
        // 어제까지 적었어야 할 결제가 밀려 있으면(서버가 꺼져 있었던 경우 등) 바꾸기 전 값으로 먼저 적는다.
        // 그러지 않으면 지난 결제가 새 금액으로 적히거나, 결제일 변경·일시정지로 사라진다.
        // 오늘 결제는 새 값을 따른다: 방금 등록하며 낸 오타를 고칠 때 틀린 거래가 남지 않게 한다
        if (fixedExpense.IsActive) FixedExpenseRecorder.AddDueTransactions(db, fixedExpense, until: today.AddDays(-1));

        var paymentDay = request.PaymentDay!.Value;
        var isActive = request.IsActive ?? fixedExpense.IsActive;
        // 다음 결제일은 날짜에 관한 설정(결제일·휴일 처리)을 바꿨거나 일시정지를 풀 때만 오늘부터 다시 센다
        var isResuming = isActive && !fixedExpense.IsActive;
        if (paymentDay != fixedExpense.PaymentDay || request.MoveToBusinessDay != fixedExpense.MoveToBusinessDay || isResuming)
            fixedExpense.NextDate = FixedExpenseSchedule.Next(today, paymentDay, request.MoveToBusinessDay, fixedExpense.LastRecordedDate, fixedExpense.StartMonth);
        fixedExpense.PaymentDay = paymentDay;
        fixedExpense.IsActive = isActive;
        Apply(fixedExpense, request, DateTime.UtcNow);
        // 읽은 뒤 저장하기 전에 자동 기록이 끼어들었으면 409 (FixedExpense.Version 설명 참고)
        if (!await TrySaveAsync(cancellationToken)) return ServiceResult<FixedExpenseResponse>.Conflict(ChangedMessage);
        return ServiceResult<FixedExpenseResponse>.Ok(await GetResponseAsync(id, cancellationToken));
    }

    public async Task<ServiceResult<bool>> DeleteAsync(int id, CancellationToken cancellationToken)
    {
        var fixedExpense = await db.FixedExpenses.FirstOrDefaultAsync(f => f.Id == id, cancellationToken);
        if (fixedExpense is null) return ServiceResult<bool>.NotFound();

        // 이미 적힌 거래는 남는다 (연결만 끊긴다, FinoraDbContext의 SetNull)
        db.FixedExpenses.Remove(fixedExpense);
        if (!await TrySaveAsync(cancellationToken)) return ServiceResult<bool>.Conflict(ChangedMessage);
        return ServiceResult<bool>.Ok(true);
    }

    // ---- 내부 도우미 ----

    // 저장. 다른 곳에서 먼저 바꿨으면(버전이 다르면) false
    private async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    // f.Category.Name, f.Account!.Name: 탐색 속성을 따라가면 EF Core가 JOIN으로 바꾼다. 계좌가 없으면 이름은 null
    private static IQueryable<FixedExpenseResponse> ToResponses(IQueryable<FixedExpense> fixedExpenses) =>
        fixedExpenses.Select(f => new FixedExpenseResponse(
            f.Id, f.Name, f.Amount, f.PaymentDay, f.CategoryId, f.Category.Name, f.AccountId, f.Account!.Name,
            f.MoveToBusinessDay, f.IsActive,
            // RecordDate는 SQL로 바꿀 수 없지만, 마지막 Select 안에서는 EF Core가 값을 가져온 뒤 C#으로 계산해 준다
            f.IsActive ? FixedExpenseSchedule.RecordDate(f.NextDate, f.MoveToBusinessDay) : null));

    private Task<FixedExpenseResponse> GetResponseAsync(int id, CancellationToken cancellationToken) =>
        ToResponses(db.FixedExpenses.Where(f => f.Id == id)).SingleAsync(cancellationToken);

    // 등록·수정 공통 값. 결제일·진행 여부는 다음 결제 날짜와 함께 정해야 해서 위에서 따로 넣는다
    private static void Apply(FixedExpense fixedExpense, SaveFixedExpenseRequest request, DateTime now)
    {
        fixedExpense.Name = request.Name.Trim();
        fixedExpense.Amount = request.Amount!.Value;
        fixedExpense.CategoryId = request.CategoryId!.Value;
        fixedExpense.AccountId = request.AccountId;
        fixedExpense.MoveToBusinessDay = request.MoveToBusinessDay;
        fixedExpense.UpdatedAt = now;
    }

    // [Required] 같은 표시로 검사할 수 없는 규칙. 문제가 없으면 null. current: 수정 중인 항목 (등록이면 null)
    private async Task<(string Field, string Message)?> ValidateAsync(
        SaveFixedExpenseRequest request, FixedExpense? current, CancellationToken cancellationToken)
    {
        if (request.Name.Trim() == "") return (nameof(request.Name), "이름을 입력하세요.");

        // 금액 규칙은 가계부 거래와 같다 (나중에 그대로 거래가 되므로)
        var amount = request.Amount!.Value;
        if (amount <= 0) return (nameof(request.Amount), "금액은 0보다 커야 합니다.");
        if (amount > TransactionService.MaxAmount) return (nameof(request.Amount), "금액이 너무 큽니다.");
        if (amount != decimal.Round(amount, 2)) return (nameof(request.Amount), "금액은 소수 둘째 자리까지 입력할 수 있습니다.");

        // 시작하는 달은 등록할 때만 정한다. 오래전 달을 받으면 지난 거래가 한꺼번에 생기므로 이번 달부터만 받는다
        if (current is null && request.StartMonth is { } startMonth)
        {
            var thisMonth = FixedExpenseSchedule.FirstDay(KoreaTime.Today(time));
            if (startMonth < thisMonth || startMonth >= thisMonth.AddMonths(12))
                return (nameof(request.StartMonth), "시작하는 달은 이번 달부터 1년 안에서 선택하세요.");
        }

        // 요청의 카테고리가 "내 지출 카테고리"인지. 남의 카테고리는 Global Query Filter 때문에 찾지 못한다
        var categoryType = await db.Categories
            .Where(c => c.Id == request.CategoryId)
            .Select(c => (CategoryType?)c.Type)
            .FirstOrDefaultAsync(cancellationToken);
        if (categoryType is null) return (nameof(request.CategoryId), "카테고리를 찾을 수 없습니다.");
        if (categoryType != CategoryType.Expense) return (nameof(request.CategoryId), "지출 카테고리를 선택하세요.");

        // 일시정지 상태로 두는 동안에는 이미 연결된 계좌가 "사용 안 함"이어도 이름 등을 고칠 수 있다.
        // 다시 진행하려면 사용 중인 계좌여야 한다
        var isActive = request.IsActive ?? current?.IsActive ?? true;
        if (request.AccountId is { } accountId
            && (isActive || accountId != current?.AccountId)
            && await AccountService.SelectableErrorAsync(db, accountId, cancellationToken) is { } message)
            return (nameof(request.AccountId), message);
        return null;
    }
}
