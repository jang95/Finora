using Finora.Api.Auth;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Finora.Api.DTOs;
using Microsoft.EntityFrameworkCore;

namespace Finora.Api.Services;

// 저금(자유저금 / 적금 / 예금) 등록·수정·삭제·상태 변경, 기록 입력, 만기 수령·중도해지 (결정 D24).
// db.Savings / db.SavingEntries / db.Categories는 Global Query Filter로 항상 "현재 사용자 것"만 보인다.
// → 다른 사람의 저금 Id는 404, 다른 사람의 카테고리 Id는 "찾을 수 없음"이 된다. (TransactionService와 같은 방식)
//
// 종류별 기록 규칙
// - 자유저금: 입금·출금·이자를 자유롭게 (출금은 현재 금액까지)
// - 적금: 입금·이자만. 출금 대신 만기 수령·중도해지(CloseAsync)
// - 예금: 원금 1번(기존 금액 또는 입금 한 건) + 이자. 출금 대신 만기 수령·중도해지
// 입금·출금은 가계부 거래가 아니다. 이자만 가계부 수입으로 함께 기록하고 연결한다(SavingEntry.TransactionId).
public class SavingService(FinoraDbContext db, CurrentUser currentUser, TimeProvider time)
{
    // 이자를 가계부 수입으로 기록할 때 기본으로 쓰는 카테고리 (DefaultCategories, Migration AddSavings가 만든 수입 대분류)
    private const string InterestCategoryName = "이자";
    // 예금자보호 한도: 금융기관 한 곳당 원금 + 이자 합쳐 1억 원 (2025년 9월부터)
    private const decimal DepositProtectionLimit = 100_000_000m;
    private const string OpeningMessage = "기존 금액은 저금 등록·수정에서 입력하세요.";
    private const string DepositOnceMessage = "예금은 원금을 한 번만 넣을 수 있습니다.";

    // ---- 저금 ----

    // 목록: 진행 중 → 완료 → 보관 순, 같은 상태 안에서는 최근 등록이 위
    public async Task<List<SavingResponse>> GetAllAsync(CancellationToken cancellationToken)
    {
        var savings = await LoadResponsesAsync(db.Savings, cancellationToken);
        // 상태 순서(enum 선언 순서 Active, Completed, Archived)로 정렬. DB에는 문자열로 저장돼 있어서
        // DB에서 정렬하면 알파벳순(Active, Archived, Completed)이 된다. 저금은 많아야 수십 개라 C#에서 정렬한다.
        return savings.OrderBy(s => s.Status).ThenByDescending(s => s.Id).ToList();
    }

    // 상세: 저금 + 기록 목록
    public async Task<ServiceResult<SavingDetailResponse>> GetAsync(int id, CancellationToken cancellationToken)
    {
        var saving = (await LoadResponsesAsync(db.Savings.Where(s => s.Id == id), cancellationToken)).SingleOrDefault();
        if (saving is null) return ServiceResult<SavingDetailResponse>.NotFound();

        // 정렬은 DTO로 바꾸기(Select) 전에 한다. 생성자로 만든 record의 속성은 EF Core가 SQL 컬럼으로 되돌려 읽지 못한다.
        var entries = await ToEntryResponses(db.SavingEntries
                .Where(e => e.SavingId == id)
                .OrderByDescending(e => e.Date)
                .ThenByDescending(e => e.Id))
            .ToListAsync(cancellationToken);
        // 이미 불러온 기록으로 계산한다 (DB에 다시 묻지 않는다)
        var history = SavingCalculator.BalanceHistory(entries.Select(e => (e.Date, e.Type, e.Amount)));
        // 계획표는 진행 중일 때만. 만기 수령·해지로 돈을 꺼내면 넣은 원금이 0이 되어 모두 "밀림"으로 나온다.
        // is { … }: 속성 패턴. 여러 조건을 한 번에 확인하고, null이 아닌 값은 변수(maturity, firstWeek)로 꺼내 쓴다
        var weeklyPlan = saving is
        {
            Status: SavingStatus.Active, PaymentType: SavingPaymentType.WeeklyIncreasing,
            MaturityDate: { } maturity, PlannedAmount: { } firstWeek,
        }
            ? SavingCalculator.WeeklyPlan(saving.StartDate, maturity, firstWeek, saving.Calculation.PaidPrincipal, KoreaTime.Today(time))
            : null;
        return ServiceResult<SavingDetailResponse>.Ok(new SavingDetailResponse(saving, entries, history, weeklyPlan));
    }

    public async Task<ServiceResult<SavingResponse>> CreateAsync(SaveSavingRequest request, CancellationToken cancellationToken)
    {
        if (ValidateSaving(request, KoreaTime.Today(time), previousStart: null) is { } error)
            return ServiceResult<SavingResponse>.Invalid(error.Field, error.Message);

        var now = DateTime.UtcNow;
        var userId = UserId;
        var saving = new Saving
        {
            // 소유자는 요청 값이 아니라 인증 정보에서 정한다. (CLAUDE.md 규칙)
            UserId = userId,
            Kind = request.Kind!.Value,
            Status = SavingStatus.Active,
            CreatedAt = now,
        };
        Apply(saving, request, now);
        db.Savings.Add(saving);

        // 이미 가입한 상품이면 기존 금액을 기록 1건(Opening)으로. 날짜는 가입일 (결정 D24: 기간별 저금 합계에서는 뺀다)
        if (request.OpeningAmount is > 0)
        {
            // Saving = saving: 아직 Id가 없는 새 저금을 탐색 속성으로 연결한다.
            // SaveChanges 한 번에 EF Core가 저금을 먼저 INSERT하고, 생긴 Id를 기록의 SavingId에 넣어 이어서 INSERT한다.
            // SaveChanges는 한 번의 DB 트랜잭션이라 둘 중 하나만 저장되는 일은 없다.
            db.SavingEntries.Add(new SavingEntry
            {
                UserId = userId,
                Saving = saving,
                Date = saving.StartDate,
                Type = SavingEntryType.Opening,
                Amount = request.OpeningAmount.Value,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        if (await CalculationErrorAsync(saving, cancellationToken) is { } calculationError)
            return ServiceResult<SavingResponse>.Invalid(nameof(request.InterestRate), calculationError);
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult<SavingResponse>.Ok(await GetResponseAsync(saving.Id, cancellationToken));
    }

    public async Task<ServiceResult<SavingResponse>> UpdateAsync(int id, SaveSavingRequest request, CancellationToken cancellationToken)
    {
        var saving = await db.Savings.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (saving is null) return ServiceResult<SavingResponse>.NotFound();

        // 종류가 바뀌면 이미 들어간 기록이 규칙에 맞지 않을 수 있다 (예: 자유저금의 출금 기록 → 적금)
        if (request.Kind != saving.Kind)
            return ServiceResult<SavingResponse>.Invalid(nameof(request.Kind), "저금 종류는 바꿀 수 없습니다.");
        if (ValidateSaving(request, KoreaTime.Today(time), previousStart: saving.StartDate) is { } error)
            return ServiceResult<SavingResponse>.Invalid(error.Field, error.Message);

        var now = DateTime.UtcNow;
        Apply(saving, request, now);

        // 기존 금액 기록을 요청 값에 맞춘다: 있으면 고치고, 없으면 만들고, 비우면 지운다
        var opening = await db.SavingEntries
            .FirstOrDefaultAsync(e => e.SavingId == id && e.Type == SavingEntryType.Opening, cancellationToken);
        if (request.OpeningAmount is > 0)
        {
            if (opening is null)
            {
                if (saving.Kind == SavingKind.Deposit && await HasEntryAsync(id, SavingEntryType.Deposit, cancellationToken))
                    return ServiceResult<SavingResponse>.Invalid(nameof(request.OpeningAmount), DepositOnceMessage + " 이미 원금 입금 기록이 있습니다.");
                db.SavingEntries.Add(new SavingEntry
                {
                    UserId = saving.UserId, SavingId = id, Type = SavingEntryType.Opening, CreatedAt = now,
                    Date = saving.StartDate, Amount = request.OpeningAmount.Value, UpdatedAt = now,
                });
            }
            else
            {
                opening.Date = saving.StartDate;
                opening.Amount = request.OpeningAmount.Value;
                opening.UpdatedAt = now;
            }
        }
        else if (opening is not null)
        {
            db.SavingEntries.Remove(opening);
        }

        if (await CalculationErrorAsync(saving, cancellationToken) is { } calculationError)
            return ServiceResult<SavingResponse>.Invalid(nameof(request.InterestRate), calculationError);
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult<SavingResponse>.Ok(await GetResponseAsync(id, cancellationToken));
    }

    // 상태 변경: 진행 중 / 완료(달성) / 보관.
    // 적금·예금은 남은 돈이 있으면 "완료"로 바로 바꿀 수 없다. 만기 수령·중도해지(CloseAsync)로 출금 기록을 남기고 끝낸다.
    public async Task<ServiceResult<SavingResponse>> UpdateStatusAsync(int id, UpdateSavingStatusRequest request, CancellationToken cancellationToken)
    {
        var saving = await db.Savings.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (saving is null) return ServiceResult<SavingResponse>.NotFound();

        var status = request.Status!.Value;
        if (status == SavingStatus.Completed && saving.Kind != SavingKind.Free
            && await BalanceAsync(id, exceptEntryId: null, cancellationToken) > 0)
            return ServiceResult<SavingResponse>.Conflict("적금·예금·청약은 만기 수령 또는 해지로 완료하세요.");

        saving.Status = status;
        saving.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult<SavingResponse>.Ok(await GetResponseAsync(id, cancellationToken));
    }

    // 저금 삭제. 기록은 DB가 함께 지운다(Cascade). 이자와 연결된 가계부 거래는 여기서 함께 지운다.
    // (기록 → 거래 외래키는 SetNull이라 DB가 거래까지 지우지 않는다. "같이 삭제"는 코드로 처리, 결정 D24)
    // 기록을 남기고 목록에서만 숨기려면 삭제 대신 "보관" 상태를 쓴다.
    public async Task<ServiceResult<bool>> DeleteAsync(int id, CancellationToken cancellationToken)
    {
        var saving = await db.Savings.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (saving is null) return ServiceResult<bool>.NotFound();

        var linkedTransactions = await db.SavingEntries
            .Where(e => e.SavingId == id && e.Transaction != null)
            .Select(e => e.Transaction!)
            .ToListAsync(cancellationToken);
        db.Transactions.RemoveRange(linkedTransactions);
        db.Savings.Remove(saving);
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult<bool>.Ok(true);
    }

    // ---- 기록 ----

    public async Task<ServiceResult<SavingEntryResponse>> CreateEntryAsync(int savingId, SaveSavingEntryRequest request, CancellationToken cancellationToken)
    {
        var saving = await db.Savings.FirstOrDefaultAsync(s => s.Id == savingId, cancellationToken);
        if (saving is null) return ServiceResult<SavingEntryResponse>.NotFound();

        var type = request.Type!.Value;
        if (type == SavingEntryType.Opening)
            return ServiceResult<SavingEntryResponse>.Invalid(nameof(request.Type), OpeningMessage);
        if (type == SavingEntryType.Withdrawal && saving.Kind != SavingKind.Free)
            return ServiceResult<SavingEntryResponse>.Invalid(nameof(request.Type), "적금·예금·청약은 출금할 수 없습니다. 만기 수령 또는 해지를 사용하세요.");
        // 청약 이자는 해지할 때 한꺼번에 받는다. 중간에 이자 기록을 넣으면 "해지 시" 계산과 겹쳐 이자가 두 번 잡힌다 (결정 D33)
        if (type == SavingEntryType.Interest && saving.Kind == SavingKind.Housing)
            return ServiceResult<SavingEntryResponse>.Invalid(nameof(request.Type), "청약 이자는 해지할 때 기록합니다.");
        if (ValidateEntry(saving, request) is { } error)
            return ServiceResult<SavingEntryResponse>.Invalid(error.Field, error.Message);
        if (await AccountErrorAsync(type, request.AccountId, currentAccountId: null, cancellationToken) is { } accountError)
            return ServiceResult<SavingEntryResponse>.Invalid(nameof(request.AccountId), accountError);

        if (saving.Status != SavingStatus.Active)
            return ServiceResult<SavingEntryResponse>.Conflict("진행 중인 저금에만 기록할 수 있습니다.");
        if (type == SavingEntryType.Deposit && saving.Kind == SavingKind.Deposit
            && (await HasEntryAsync(savingId, SavingEntryType.Deposit, cancellationToken)
                || await HasEntryAsync(savingId, SavingEntryType.Opening, cancellationToken)))
            return ServiceResult<SavingEntryResponse>.Conflict(DepositOnceMessage);
        if (type == SavingEntryType.Withdrawal
            && request.Amount!.Value > await BalanceAsync(savingId, exceptEntryId: null, cancellationToken))
            return ServiceResult<SavingEntryResponse>.Invalid(nameof(request.Amount), "현재 금액보다 많이 뺄 수 없습니다.");

        var now = DateTime.UtcNow;
        var entry = new SavingEntry { UserId = saving.UserId, SavingId = savingId, Type = type, CreatedAt = now };
        Apply(entry, request, now);

        if (type == SavingEntryType.Interest && (request.RecordAsIncome ?? true))
        {
            var category = await ResolveIncomeCategoryAsync(request.CategoryId, cancellationToken);
            if (category.Error is not null)
                return ServiceResult<SavingEntryResponse>.Invalid(nameof(request.CategoryId), category.Error);
            // 새 거래를 탐색 속성으로 연결 → SaveChanges 한 번에 거래 INSERT 후 그 Id로 기록 INSERT (CreateAsync의 Opening 설명 참고)
            entry.Transaction = NewIncomeTransaction(saving.UserId, now);
            ApplyIncome(entry.Transaction, entry, saving, category.Id!.Value, now);
        }

        db.SavingEntries.Add(entry);
        if (await CalculationErrorAsync(saving, cancellationToken) is { } calculationError)
            return ServiceResult<SavingEntryResponse>.Invalid(nameof(request.Amount), calculationError);
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult<SavingEntryResponse>.Ok(await GetEntryResponseAsync(entry.Id, cancellationToken));
    }

    public async Task<ServiceResult<SavingEntryResponse>> UpdateEntryAsync(
        int savingId, int entryId, SaveSavingEntryRequest request, CancellationToken cancellationToken)
    {
        // Include: 연결된 저금·거래를 같은 조회로 함께 가져온다 (JOIN). 아래에서 값을 바꾸면 SaveChanges가 함께 UPDATE한다.
        var entry = await db.SavingEntries
            .Include(e => e.Saving)
            .Include(e => e.Transaction)
            .FirstOrDefaultAsync(e => e.Id == entryId && e.SavingId == savingId, cancellationToken);
        if (entry is null) return ServiceResult<SavingEntryResponse>.NotFound();

        if (entry.Type == SavingEntryType.Opening)
            return ServiceResult<SavingEntryResponse>.Conflict(OpeningMessage);
        if (request.Type != entry.Type)
            return ServiceResult<SavingEntryResponse>.Invalid(nameof(request.Type), "기록 종류는 바꿀 수 없습니다. 지우고 다시 입력하세요.");
        if (ValidateEntry(entry.Saving, request) is { } error)
            return ServiceResult<SavingEntryResponse>.Invalid(error.Field, error.Message);
        if (await AccountErrorAsync(entry.Type, request.AccountId, entry.AccountId, cancellationToken) is { } accountError)
            return ServiceResult<SavingEntryResponse>.Invalid(nameof(request.AccountId), accountError);
        if (entry.Type == SavingEntryType.Withdrawal
            && request.Amount!.Value > await BalanceAsync(savingId, exceptEntryId: entryId, cancellationToken))
            return ServiceResult<SavingEntryResponse>.Invalid(nameof(request.Amount), "현재 금액보다 많이 뺄 수 없습니다.");

        var now = DateTime.UtcNow;
        Apply(entry, request, now);

        // 이자 기록은 연결된 가계부 수입도 맞춘다: 켬 → 고치거나 새로 만들기, 끔 → 지우기
        if (entry.Type == SavingEntryType.Interest)
        {
            if (request.RecordAsIncome ?? true)
            {
                // 카테고리를 비우면 지금 연결된 거래의 카테고리를 그대로 쓴다 (없으면 "이자")
                var category = await ResolveIncomeCategoryAsync(request.CategoryId ?? entry.Transaction?.CategoryId, cancellationToken);
                if (category.Error is not null)
                    return ServiceResult<SavingEntryResponse>.Invalid(nameof(request.CategoryId), category.Error);
                entry.Transaction ??= NewIncomeTransaction(entry.UserId, now);
                ApplyIncome(entry.Transaction, entry, entry.Saving, category.Id!.Value, now);
            }
            else if (entry.Transaction is not null)
            {
                db.Transactions.Remove(entry.Transaction);
                entry.Transaction = null;
            }
        }

        if (await CalculationErrorAsync(entry.Saving, cancellationToken) is { } calculationError)
            return ServiceResult<SavingEntryResponse>.Invalid(nameof(request.Amount), calculationError);
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult<SavingEntryResponse>.Ok(await GetEntryResponseAsync(entryId, cancellationToken));
    }

    // 기록 삭제. 이자 기록이면 연결된 가계부 수입도 함께 지운다 (DeleteAsync 설명 참고)
    public async Task<ServiceResult<bool>> DeleteEntryAsync(int savingId, int entryId, CancellationToken cancellationToken)
    {
        var entry = await db.SavingEntries
            .Include(e => e.Transaction)
            .FirstOrDefaultAsync(e => e.Id == entryId && e.SavingId == savingId, cancellationToken);
        if (entry is null) return ServiceResult<bool>.NotFound();
        if (entry.Type == SavingEntryType.Opening)
            return ServiceResult<bool>.Conflict(OpeningMessage);

        if (entry.Transaction is not null) db.Transactions.Remove(entry.Transaction);
        db.SavingEntries.Remove(entry);
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult<bool>.Ok(true);
    }

    // 만기 수령·중도해지 (적금·예금), 해지 (청약). 한 번에 처리한다:
    //   ① 받은 이자가 있으면 이자 기록 (+ 가계부 수입)
    //   ② 남은 금액 전부를 출금 기록 (메모 "만기 수령" / "중도해지" / 청약은 "해지"). 계좌를 골랐으면 이 출금에만 연결한다 (결정 D35)
    //   ③ 상태를 완료로
    // 모두 SaveChanges 한 번이라 중간에 실패하면 아무것도 저장되지 않는다.
    public async Task<ServiceResult<SavingDetailResponse>> CloseAsync(int id, CloseSavingRequest request, CancellationToken cancellationToken)
    {
        var saving = await db.Savings.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (saving is null) return ServiceResult<SavingDetailResponse>.NotFound();

        var date = request.Date!.Value;
        if (DateRules.Error(date) is { } dateError)
            return ServiceResult<SavingDetailResponse>.Invalid(nameof(request.Date), dateError);
        if (date < saving.StartDate)
            return ServiceResult<SavingDetailResponse>.Invalid(nameof(request.Date), "날짜는 가입일 이후여야 합니다.");
        var interest = request.Interest ?? 0m;
        if (interest < 0)
            return ServiceResult<SavingDetailResponse>.Invalid(nameof(request.Interest), "이자는 0 이상이어야 합니다.");
        if (interest > 0 && AmountError(interest) is { } amountError)
            return ServiceResult<SavingDetailResponse>.Invalid(nameof(request.Interest), amountError);
        // 받은 돈이 들어간 계좌 (선택, 결정 D35). 새로 고르는 것이라 기록 입력과 같은 검사(내 계좌 + 사용 중)
        if (await AccountErrorAsync(SavingEntryType.Withdrawal, request.AccountId, currentAccountId: null, cancellationToken) is { } accountError)
            return ServiceResult<SavingDetailResponse>.Invalid(nameof(request.AccountId), accountError);

        if (saving.Kind == SavingKind.Free)
            return ServiceResult<SavingDetailResponse>.Conflict("자유저금은 출금한 뒤 상태를 완료로 바꾸세요.");
        if (saving.Status != SavingStatus.Active)
            return ServiceResult<SavingDetailResponse>.Conflict("진행 중인 저금만 만기 수령·해지할 수 있습니다.");

        var now = DateTime.UtcNow;
        // 청약은 만기가 없어서 어떤 방법이든 "해지"로 기록한다 (중도해지 금리 불이익도 없다)
        var label = saving.Kind == SavingKind.Housing ? "해지"
            : request.Type == SavingCloseType.Maturity ? "만기 수령" : "중도해지";
        var balance = await BalanceAsync(id, exceptEntryId: null, cancellationToken);

        if (interest > 0)
        {
            var interestEntry = new SavingEntry
            {
                UserId = saving.UserId, SavingId = id, Type = SavingEntryType.Interest, CreatedAt = now, UpdatedAt = now,
                Date = date, Amount = interest, Memo = $"{label} 이자",
            };
            if (request.RecordInterestAsIncome ?? true)
            {
                var category = await ResolveIncomeCategoryAsync(request.CategoryId, cancellationToken);
                if (category.Error is not null)
                    return ServiceResult<SavingDetailResponse>.Invalid(nameof(request.CategoryId), category.Error);
                interestEntry.Transaction = NewIncomeTransaction(saving.UserId, now);
                ApplyIncome(interestEntry.Transaction, interestEntry, saving, category.Id!.Value, now);
                // 저금 기록 메모("만기 수령 이자")는 그 저금 화면 안에서 보니 이름이 없어도 되지만,
                // 가계부에서는 어느 저금의 이자인지 알 수 있게 이름을 붙인다 (예: "○○ 예금 만기 수령 이자")
                interestEntry.Transaction.Memo = $"{saving.Name} {interestEntry.Memo}";
            }
            db.SavingEntries.Add(interestEntry);
            balance += interest;
        }

        // 받은 돈(원금 + 이자)을 모두 꺼냈으므로 현재 금액이 0이 된다
        if (balance > 0)
        {
            db.SavingEntries.Add(new SavingEntry
            {
                UserId = saving.UserId, SavingId = id, Type = SavingEntryType.Withdrawal, CreatedAt = now, UpdatedAt = now,
                Date = date, Amount = balance, Memo = label, AccountId = request.AccountId,
            });
        }

        saving.Status = SavingStatus.Completed;
        saving.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    // ---- 기존 금액 추정 ----

    // 이미 가입한 적금의 기존 금액 = 납입한 회차까지의 원금 (정액: 회차 × 월 납입액, 26주형: 1~n주차 합).
    // DB를 쓰지 않는 계산이다. 화면이 금액을 직접 곱하지 않도록(금액 계산은 Backend decimal, 결정 D4) API로 둔다.
    // 자유적립은 회차마다 금액이 달라 추정할 수 없어서 받지 않는다 (총액을 직접 입력)
    public ServiceResult<OpeningEstimateResponse> EstimateOpening(OpeningEstimateRequest request)
    {
        var paymentType = request.PaymentType!.Value;
        var planned = request.PlannedAmount!.Value;
        var start = request.StartDate!.Value;
        var maturity = request.MaturityDate!.Value;

        if (paymentType == SavingPaymentType.Flexible)
            return ServiceResult<OpeningEstimateResponse>.Invalid(nameof(request.PaymentType), "자유적립은 기존 금액을 직접 입력하세요.");
        if (AmountError(planned) is { } amountError)
            return ServiceResult<OpeningEstimateResponse>.Invalid(nameof(request.PlannedAmount), amountError);
        // 저장하지 않는 계산이지만 날짜는 똑같이 확인한다. 연도를 잘못 친 날짜로 계산하면 터무니없는 금액이 입력칸에 채워진다
        if (DateRules.SavingStartError(start) is { } startError)
            return ServiceResult<OpeningEstimateResponse>.Invalid(nameof(request.StartDate), startError);
        if (DateRules.Error(maturity) is { } maturityError)
            return ServiceResult<OpeningEstimateResponse>.Invalid(nameof(request.MaturityDate), maturityError);
        if (maturity <= start)
            return ServiceResult<OpeningEstimateResponse>.Invalid(nameof(request.MaturityDate), "만기일은 가입일보다 뒤여야 합니다.");

        var total = SavingCalculator.TotalCount(paymentType, start, maturity);
        // ?? : 회차를 보내지 않았으면 오늘(한국 시간)까지 돌아온 회차
        var count = request.Count ?? SavingCalculator.DueCount(paymentType, start, maturity, KoreaTime.Today(time));
        if (count < 0 || count > total)
            return ServiceResult<OpeningEstimateResponse>.Invalid(nameof(request.Count), $"납입 회차는 0~{total} 사이로 입력하세요.");

        return ServiceResult<OpeningEstimateResponse>.Ok(
            new OpeningEstimateResponse(count, total, SavingCalculator.PaidByCount(paymentType, planned, count)));
    }

    // ---- 기간 합계 ----

    // 기간별 저금 합계 + 전체 현재 금액 + 예금자보호 안내 (SavingsSummaryResponse 설명 참고)
    //
    // 이자를 "이번 기간 저금"에 더하는 이유: 받은 이자는 가계부 수입으로도 기록돼 합계(수입 − 지출)에 이미 들어 있지만,
    // 실제 돈은 지갑이 아니라 저금 안에 있다. 그래서 "저금 후 남은 돈 = 합계 − 저금"에서 이자만큼 빼야 맞다.
    // 또 만기 수령·해지의 출금에는 이자도 섞여 나오므로, 이자를 넣을 때 더해 둬야 꺼낼 때와 짝이 맞는다.
    public async Task<ServiceResult<SavingsSummaryResponse>> GetSummaryAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        if (StatisticsService.ValidatePeriod<SavingsSummaryResponse>(from, to) is { } error) return error;

        // 기록 종류별 기간 합계를 SQL 한 번으로: GROUP BY "Type" → 종류마다 SUM
        var sums = await db.SavingEntries
            .Where(e => e.Date >= from && e.Date <= to && e.Type != SavingEntryType.Opening)
            .GroupBy(e => e.Type)
            .Select(g => new { Type = g.Key, Amount = g.Sum(e => e.Amount) })
            .ToDictionaryAsync(x => x.Type, x => x.Amount, cancellationToken);
        // GetValueOrDefault: 그 종류 기록이 없으면 사전에 키가 없다 → 0
        var deposited = sums.GetValueOrDefault(SavingEntryType.Deposit);
        var withdrawn = sums.GetValueOrDefault(SavingEntryType.Withdrawal);
        var interest = sums.GetValueOrDefault(SavingEntryType.Interest);

        var totalBalance = await db.SavingEntries
            .Where(e => e.Date <= to)
            .SumAsync(e => e.Type == SavingEntryType.Withdrawal ? -e.Amount : e.Amount, cancellationToken);

        // 금융기관별 현재 금액 (오늘 기준, 기간과 무관). 탐색 속성 e.Saving.BankName → SQL JOIN
        // 청약은 예금자보호 대상이 아니라(주택도시기금, 정부 관리) 합계에서 뺀다 (결정 D33)
        var banks = await db.SavingEntries
            .Where(e => e.Saving.BankName != null && e.Saving.Kind != SavingKind.Housing)
            .GroupBy(e => e.Saving.BankName!)
            .Select(g => new { BankName = g.Key, Balance = g.Sum(e => e.Type == SavingEntryType.Withdrawal ? -e.Amount : e.Amount) })
            .ToListAsync(cancellationToken);
        var warnings = banks
            .Where(b => b.Balance > DepositProtectionLimit)
            .OrderByDescending(b => b.Balance)
            .Select(b => new BankProtectionResponse(b.BankName, b.Balance, DepositProtectionLimit, b.Balance - DepositProtectionLimit))
            .ToList();

        return ServiceResult<SavingsSummaryResponse>.Ok(new SavingsSummaryResponse(
            from, to, deposited, withdrawn, interest, deposited + interest - withdrawn, totalBalance, warnings));
    }

    // ---- 내부 도우미 ----

    private string UserId => currentUser.Id ?? throw new InvalidOperationException("로그인한 사용자가 없습니다.");

    // 저금 → 응답 DTO (현재 금액 + 계산 결과). 예상 이자·계획 대비는 기록 전체와 "오늘"이 있어야 계산할 수 있어서
    // SQL 한 번으로 만들지 않고, 저금과 그 기록을 불러온 다음 C#에서 SavingCalculator로 계산한다.
    // 조회는 두 번(저금 목록 1번 + 그 저금들의 기록 1번)이다. 저금마다 기록을 따로 조회하면 저금 수만큼 쿼리가 나가므로(N+1 문제) 한 번에 가져온다.
    // db.SavingEntries에도 Global Query Filter가 붙으므로 내 기록만 온다.
    private async Task<List<SavingResponse>> LoadResponsesAsync(IQueryable<Saving> query, CancellationToken cancellationToken)
    {
        // AsNoTracking: 읽기만 할 때 EF Core가 변경 추적(나중에 SaveChanges로 UPDATE할 준비)을 하지 않아 가볍다
        var savings = await query.AsNoTracking().ToListAsync(cancellationToken);
        var ids = savings.Select(s => s.Id).ToList();
        // ids.Contains(...) → SQL의 WHERE "SavingId" IN (…)
        var entries = await db.SavingEntries.AsNoTracking()
            .Where(e => ids.Contains(e.SavingId))
            .ToListAsync(cancellationToken);
        // ToLookup: SavingId별로 묶은 사전. lookup[id]는 기록이 없으면 빈 목록을 돌려준다 (Dictionary와 달리 예외가 없다)
        var bySaving = entries.ToLookup(e => e.SavingId);
        var today = KoreaTime.Today(time);

        return savings.Select(s =>
        {
            var list = bySaving[s.Id].ToList();
            // 현재 금액: 출금만 빼고 나머지(기존 금액·입금·이자)는 더한다
            var balance = list.Sum(e => e.Type == SavingEntryType.Withdrawal ? -e.Amount : e.Amount);
            return new SavingResponse(
                s.Id, s.Name, s.Kind, s.BankName, s.TargetAmount, s.StartDate, s.MaturityDate, s.InterestRate,
                s.InterestMethod, s.TaxType, s.IsHighIncome, s.IsYouthHousing, s.TaxRate, s.PaymentType, s.PlannedAmount, s.Status, s.Memo,
                balance, SavingCalculator.Calculate(s, list, today));
        }).ToList();
    }

    // 기록 → 응답 DTO. 연결된 거래가 있으면 그 카테고리 Id·이름을, 연결된 계좌가 있으면 계좌 이름을 JOIN으로 가져온다 (없으면 null)
    private static IQueryable<SavingEntryResponse> ToEntryResponses(IQueryable<SavingEntry> entries) =>
        entries.Select(e => new SavingEntryResponse(
            e.Id, e.Date, e.Type, e.Amount, e.Memo, e.TransactionId,
            e.Transaction!.CategoryId, e.Transaction.Category!.Name,
            e.AccountId, e.Account!.Name));

    // 저장하기 전에 예상 이자를 계산해 본다. 계산할 수 없으면 안내 문구, 괜찮으면 null.
    // 저금과 기록을 등록하거나 고치는 곳에서 SaveChanges 바로 앞에 부른다.
    // 월복리는 기간이 아주 길고 이율이 아주 높으면 decimal에 담을 수 있는 값(약 7.9 × 10²⁸)을 넘어 OverflowException이 난다.
    // (TypeScript의 number나 C#의 double은 넘치면 조용히 Infinity가 되지만, decimal은 예외를 던진다)
    // 저장한 뒤에 계산하면 예외가 나도 행은 이미 남아 있다. 목록은 모든 저금을 계산하므로(LoadResponsesAsync)
    // 그 한 건 때문에 저금 화면이 통째로 500이 되고, 화면이 안 열리니 지울 수도 없다.
    private async Task<string?> CalculationErrorAsync(Saving saving, CancellationToken cancellationToken)
    {
        // LoadAsync: 이 저금의 기록을 불러와 추적한다(변경 추적).
        // 이미 추적 중인 기록은 DB 값으로 덮어쓰지 않아서, 이번 요청에서 고친 값이 그대로 남는다
        await db.SavingEntries.Where(e => e.SavingId == saving.Id).LoadAsync(cancellationToken);
        // Local: 지금 추적 중인 것들. 방금 Add한 기록은 들어 있고 Remove한 기록은 빠져 있다 → 저장된 뒤의 기록과 같다
        var entries = db.SavingEntries.Local.Where(e => e.SavingId == saving.Id).ToList();
        try
        {
            SavingCalculator.Calculate(saving, entries, KoreaTime.Today(time));
            return null;
        }
        catch (OverflowException)
        {
            return "예상 이자가 너무 커서 계산할 수 없습니다. 만기일과 연이율을 확인하세요.";
        }
    }

    private async Task<SavingResponse> GetResponseAsync(int id, CancellationToken cancellationToken) =>
        (await LoadResponsesAsync(db.Savings.Where(s => s.Id == id), cancellationToken)).Single();

    private async Task<SavingEntryResponse> GetEntryResponseAsync(int id, CancellationToken cancellationToken) =>
        await ToEntryResponses(db.SavingEntries.Where(e => e.Id == id)).SingleAsync(cancellationToken);

    // 현재 금액. 출금 수정 때는 고치는 기록 자신(exceptEntryId)을 빼고 계산한다
    private Task<decimal> BalanceAsync(int savingId, int? exceptEntryId, CancellationToken cancellationToken) =>
        db.SavingEntries
            .Where(e => e.SavingId == savingId && e.Id != exceptEntryId)
            .SumAsync(e => e.Type == SavingEntryType.Withdrawal ? -e.Amount : e.Amount, cancellationToken);

    private Task<bool> HasEntryAsync(int savingId, SavingEntryType type, CancellationToken cancellationToken) =>
        db.SavingEntries.AnyAsync(e => e.SavingId == savingId && e.Type == type, cancellationToken);

    // 이자 수입의 카테고리를 정한다. 요청한 Id가 있으면 "내 수입 카테고리"인지 확인하고, 없으면 내 "이자" 수입 대분류를 쓴다.
    // (Id, Error) 튜플: 둘 중 하나만 채워서 돌려준다
    private async Task<(int? Id, string? Error)> ResolveIncomeCategoryAsync(int? categoryId, CancellationToken cancellationToken)
    {
        if (categoryId is not null)
        {
            // Global Query Filter 때문에 남의 카테고리는 찾지 못한다 → "찾을 수 없음" (TransactionService.ValidateAsync와 같은 확인)
            var type = await db.Categories
                .Where(c => c.Id == categoryId)
                .Select(c => (CategoryType?)c.Type)
                .FirstOrDefaultAsync(cancellationToken);
            if (type is null) return (null, "카테고리를 찾을 수 없습니다.");
            if (type != CategoryType.Income) return (null, "이자는 수입 카테고리를 선택하세요.");
            return (categoryId, null);
        }

        var defaultId = await db.Categories
            .Where(c => c.Type == CategoryType.Income && c.ParentId == null && c.Name == InterestCategoryName)
            .Select(c => (int?)c.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return defaultId is null
            ? (null, $"\"{InterestCategoryName}\" 수입 카테고리가 없습니다. 수입 카테고리를 선택하세요.")
            : (defaultId, null);
    }

    private static Transaction NewIncomeTransaction(string userId, DateTime now) =>
        new() { UserId = userId, Type = TransactionType.Income, CreatedAt = now };

    // 이자 기록의 날짜·금액을 가계부 수입 거래에 옮긴다. 메모가 없으면 "저금 이름 이자"
    private static void ApplyIncome(Transaction transaction, SavingEntry entry, Saving saving, int categoryId, DateTime now)
    {
        transaction.Date = entry.Date;
        transaction.Amount = entry.Amount;
        transaction.CategoryId = categoryId;
        transaction.Memo = entry.Memo ?? $"{saving.Name} {InterestCategoryName}";
        transaction.UpdatedAt = now;
    }

    // 요청 값을 저금 Entity에 옮긴다 (등록·수정 공통). 종류에 맞지 않는 칸은 null로 비운다.
    private static void Apply(Saving saving, SaveSavingRequest request, DateTime now)
    {
        saving.Name = request.Name.Trim();
        saving.BankName = Clean(request.BankName);
        var isHousing = saving.Kind == SavingKind.Housing;
        // 목표 금액: 자유저금, 청약(선택 — 예: 민영주택 청약 예치기준금액)
        saving.TargetAmount = saving.Kind == SavingKind.Free || isHousing ? request.TargetAmount : null;
        saving.StartDate = request.StartDate!.Value;
        // 청약은 만기가 없고, 금리는 정부 고시 구간 금리로 계산한다 → 만기일·연이율을 저장하지 않는다 (결정 D33)
        saving.MaturityDate = isHousing ? null : request.MaturityDate;
        saving.InterestRate = isHousing ? null : request.InterestRate;
        saving.IsYouthHousing = isHousing && request.IsYouthHousing == true;
        // ??: 왼쪽이 null이면 오른쪽 값. 비우면 단리, 일반과세
        saving.InterestMethod = request.InterestMethod ?? InterestMethod.Simple;
        saving.TaxType = request.TaxType ?? SavingTaxType.General;
        // 소득 구분은 상호금융 저율과세에서만 의미가 있다. 다른 유형이면 false로 맞춰 둔다
        saving.IsHighIncome = saving.TaxType == SavingTaxType.MutualLowRate && request.IsHighIncome == true;
        // 세율은 가입일 기준으로 계산해 저장한다 → 가입일을 고치면 세율도 다시 계산된다 (결정 D32)
        saving.TaxRate = SavingTaxRules.Rate(saving.TaxType, saving.StartDate, saving.IsHighIncome);
        saving.PaymentType = saving.Kind == SavingKind.Installment ? request.PaymentType : null;
        saving.PlannedAmount = saving.Kind == SavingKind.Deposit ? null : request.PlannedAmount;
        saving.Memo = Clean(request.Memo);
        saving.UpdatedAt = now;
    }

    private static void Apply(SavingEntry entry, SaveSavingEntryRequest request, DateTime now)
    {
        entry.Date = request.Date!.Value;
        entry.Amount = request.Amount!.Value;
        entry.Memo = Clean(request.Memo);
        // 이자에는 AccountErrorAsync가 계좌를 막으므로 여기 오는 값은 항상 null이다
        entry.AccountId = request.AccountId;
        entry.UpdatedAt = now;
    }

    // 공백만 있는 글자는 저장하지 않는다(null)
    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // 저금 입력값 확인 (종류별 필수 칸 등). 문제가 없으면 null.
    // 반환 타입 (string Field, string Message)?: 이름 붙은 튜플 + "?" → "오류 한 건 또는 없음".
    // 호출하는 쪽은 `if (ValidateSaving(request) is { } error)`로 "null이 아니면 error라는 이름으로 받기"를 한다 (속성 패턴)
    // previousStart: 수정할 때 원래 가입일. 이미 미래 가입일로 저장된 저금은 가입일을 그대로 두면 다른 칸을 고칠 수 있게 한다
    private static (string Field, string Message)? ValidateSaving(SaveSavingRequest request, DateOnly today, DateOnly? previousStart)
    {
        if (request.Name.Trim() == "")
            return (nameof(request.Name), "저금 이름을 입력하세요.");

        var kind = request.Kind!.Value;
        var start = request.StartDate!.Value;

        // 가입일(시작일)은 오늘까지만. 아직 가입하지 않은 저금은 등록하지 않는다 (기록 날짜도 가입일 이후만 받는다)
        if (start > today && start != previousStart)
            return (nameof(request.StartDate), "가입일은 오늘보다 뒤일 수 없습니다.");
        if (DateRules.SavingStartError(start) is { } startError)
            return (nameof(request.StartDate), startError);
        // 청약의 만기일은 보내도 저장하지 않으므로(Apply) 확인하지 않는다
        if (kind != SavingKind.Housing && request.MaturityDate is { } maturity && DateRules.Error(maturity) is { } maturityError)
            return (nameof(request.MaturityDate), maturityError);
        // 청약(주택도시기금)은 상호금융 예탁금이 아니라 저율과세 대상이 아니다
        if (kind == SavingKind.Housing && request.TaxType == SavingTaxType.MutualLowRate)
            return (nameof(request.TaxType), "청약은 상호금융 저율과세를 고를 수 없습니다.");

        if (kind == SavingKind.Free)
        {
            if (request.MaturityDate is { } targetDate && targetDate <= start)
                return (nameof(request.MaturityDate), "목표일은 시작일보다 뒤여야 합니다.");
        }
        // 적금·예금만 만기일·연이율 필수. 청약은 받지 않는다 (보내도 저장하지 않음, Apply)
        else if (kind != SavingKind.Housing)
        {
            if (request.MaturityDate is null)
                return (nameof(request.MaturityDate), "만기일을 입력하세요.");
            if (request.MaturityDate <= start)
                return (nameof(request.MaturityDate), "만기일은 가입일보다 뒤여야 합니다.");
            if (request.InterestRate is null)
                return (nameof(request.InterestRate), "연이율을 입력하세요.");
        }

        if (request.InterestRate is { } rate && (rate < 0 || rate > 100 || rate != decimal.Round(rate, 3)))
            return (nameof(request.InterestRate), "연이율은 0~100 사이, 소수 셋째 자리까지 입력하세요.");

        if (kind == SavingKind.Installment)
        {
            if (request.PaymentType is null)
                return (nameof(request.PaymentType), "납입 방식을 선택하세요.");
            // 정액·26주형은 계획 금액(월 납입액·첫 주 금액)이 있어야 일정을 계산할 수 있다. 자유적립은 선택
            if (request.PaymentType != SavingPaymentType.Flexible && request.PlannedAmount is null)
                return (nameof(request.PlannedAmount),
                    request.PaymentType == SavingPaymentType.Fixed ? "월 납입액을 입력하세요." : "첫 주 금액을 입력하세요.");
        }

        if (kind is SavingKind.Free or SavingKind.Housing && request.TargetAmount is { } target && AmountError(target) is { } targetError)
            return (nameof(request.TargetAmount), targetError);
        if (kind != SavingKind.Deposit && request.PlannedAmount is { } planned && AmountError(planned) is { } plannedError)
            return (nameof(request.PlannedAmount), plannedError);
        // 기존 금액 0은 "없음"으로 본다. 음수·너무 큰 값·소수 셋째 자리는 거절
        if (request.OpeningAmount is { } opening && opening != 0 && AmountError(opening) is { } openingError)
            return (nameof(request.OpeningAmount), openingError);

        return null;
    }

    // 기록 입력값 확인 (금액·날짜). 종류별 규칙(출금 가능 여부 등)은 호출하는 쪽에서 확인한다
    private static (string Field, string Message)? ValidateEntry(Saving saving, SaveSavingEntryRequest request)
    {
        if (AmountError(request.Amount!.Value) is { } amountError)
            return (nameof(request.Amount), amountError);
        if (DateRules.Error(request.Date!.Value) is { } dateError)
            return (nameof(request.Date), dateError);
        if (request.Date.Value < saving.StartDate)
            return (nameof(request.Date), "날짜는 시작일(가입일) 이후여야 합니다.");
        return null;
    }

    // 입금·출금에 고른 계좌 확인 (결정 D35). 문제가 없으면 null.
    // - 기록에 이미 연결된 계좌를 그대로 두면 통과 (사용 안 함으로 바꾼 계좌의 옛 기록도 금액·메모는 고칠 수 있게. 거래와 같은 규칙)
    // - 이자에는 계좌를 연결하지 않는다: 이자는 저금 안에 쌓이는 돈이라 계좌에도 더하면 총자산에서 두 번 센다 (결정 D30)
    // - 새로 고른 계좌는 내 계좌 + 사용 중 (AccountService.SelectableErrorAsync, 거래와 같은 헬퍼). 증권 계좌도 된다
    private async Task<string?> AccountErrorAsync(SavingEntryType type, int? accountId, int? currentAccountId, CancellationToken cancellationToken)
    {
        if (accountId is null || accountId == currentAccountId) return null;
        if (type is not (SavingEntryType.Deposit or SavingEntryType.Withdrawal))
            return "계좌는 입금·출금에서만 선택할 수 있습니다.";
        return await AccountService.SelectableErrorAsync(db, accountId.Value, cancellationToken);
    }

    // 금액 공통 규칙 (TransactionService.ValidateAsync와 같다). 문제가 없으면 null
    private static string? AmountError(decimal amount)
    {
        if (amount <= 0) return "금액은 0보다 커야 합니다.";
        if (amount > TransactionService.MaxAmount) return "금액이 너무 큽니다.";
        if (amount != decimal.Round(amount, 2)) return "금액은 소수 둘째 자리까지 입력할 수 있습니다.";
        return null;
    }
}
