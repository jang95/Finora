using System.Globalization;
using Finora.Api.Auth;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Finora.Api.DTOs;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Finora.Api.Services;

// 계좌 등록·수정·삭제 (결정 D30).
// db.Accounts는 Global Query Filter로 항상 "현재 사용자 것"만 보인다 → 다른 사람의 계좌 Id는 404가 된다.
// StockService: 총자산에 주식 평가금액을 더하려고 받는다 (의존성 주입: Program.cs에 등록된 것을 ASP.NET Core가 넣어 준다)
public class AccountService(FinoraDbContext db, CurrentUser currentUser, TimeProvider time, StockService stocks)
{
    private const string DuplicateNameMessage = "같은 이름의 계좌가 이미 있습니다.";

    // 자산 변화 그래프는 달마다 쿼리를 보내므로 기간을 2년으로 제한한다 (결정 D36)
    private const int MaxHistoryMonths = 24;

    // 목록: 사용 중인 계좌 먼저, 그 안에서는 등록한 순서
    public Task<List<AccountResponse>> GetAllAsync(CancellationToken cancellationToken) =>
        ToResponses(db.Accounts.OrderByDescending(a => a.IsActive).ThenBy(a => a.Id), KoreaTime.Today(time)).ToListAsync(cancellationToken);

    // 총자산 = 계좌 합계 + 저금 합계 + 주식 평가금액 (결정 D30, D31). 화면에서 더하지 않고 여기서 decimal로 계산한다 (결정 D4)
    public async Task<AssetSummaryResponse> GetSummaryAsync(CancellationToken cancellationToken)
    {
        // 계좌별 잔액은 DB가 계산하고, 몇 개 안 되는 계좌 합계만 C#에서 더한다. 잔액 식을 ToResponses 한 곳에만 두려는 것이다.
        // (ToResponses 뒤에 SumAsync를 붙이면 EF Core가 SQL로 바꾸지 못해 실행 오류가 난다)
        var accountTotal = (await GetAllAsync(cancellationToken)).Sum(a => a.Balance);

        var savingTotal = await SavingTotalAsync(KoreaTime.Today(time), cancellationToken);

        // 주식은 투자 화면 합계와 같은 계산을 그대로 쓴다 → 두 화면의 숫자가 어긋나지 않는다
        var stockTotal = (await stocks.GetSummaryAsync(cancellationToken)).MarketValue;

        return new AssetSummaryResponse(accountTotal, savingTotal, stockTotal, accountTotal + savingTotal + stockTotal);
    }

    // 자산 변화 그래프용: 달마다 그달 말일 기준 계좌·저금·주식 합계 (결정 D36, 통계 위젯 ⑭)
    // 값은 GetSummaryAsync와 같은 식을 "오늘" 대신 그 날짜로 계산한다 (ToResponses·SavingTotalAsync에 날짜를 넘긴다).
    // 단, 주식은 과거 시세가 없으므로 모든 달을 "그날 보유분의 매입금액"으로 센다 → 이번 달 값은 자산 화면(평가금액)과 다를 수 있다
    // 쿼리 수: 달마다 계좌 1번 + 저금 1번 (계좌 수와 상관없이 SQL 하나), 주식은 전체 거래를 한 번 읽어 C#에서 계산한다.
    // 최대 24개월이라 많아야 50번 정도다. 계좌마다·달마다 따로 부르지 않는다 (N+1을 피한다)
    public async Task<ServiceResult<List<AssetHistoryResponse>>> GetHistoryAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        // 날짜 범위 검사는 통계 API와 같은 규칙을 그대로 쓴다
        if (StatisticsService.ValidatePeriod<List<AssetHistoryResponse>>(from, to) is { } error) return error;
        var monthCount = (to.Year * 12 + to.Month) - (from.Year * 12 + from.Month) + 1;
        if (monthCount > MaxHistoryMonths)
            return ServiceResult<List<AssetHistoryResponse>>.Invalid("to", $"최대 {MaxHistoryMonths}개월까지 조회할 수 있습니다.");

        // 기준 날짜 목록: 그달 말일, 단 to나 오늘이 더 이르면 그날. 오늘 이후 달은 아직 없으니 넣지 않는다
        var today = KoreaTime.Today(time);
        var dates = new List<DateOnly>();
        var firstMonth = new DateOnly(from.Year, from.Month, 1);
        for (var i = 0; i < monthCount; i++)
        {
            var monthStart = firstMonth.AddMonths(i);
            if (monthStart > today) break;
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);
            // new[] { ... }.Min(): 셋 중 가장 이른 날짜 (DateOnly도 크기 비교가 된다)
            dates.Add(new[] { monthEnd, to, today }.Min());
        }

        var stockTotals = await stocks.GetCostBasisHistoryAsync(dates, cancellationToken);
        var result = new List<AssetHistoryResponse>(dates.Count);
        for (var i = 0; i < dates.Count; i++)
        {
            var date = dates[i];
            // 그 날짜에 아직 시작하지 않은 계좌(기준일이 뒤)는 0으로 본다 → 목록에서 빼면 된다. 사용 안 함 계좌는 포함 (summary와 같다)
            var accountTotal = (await ToResponses(db.Accounts.Where(a => a.OpeningDate <= date), date).ToListAsync(cancellationToken))
                .Sum(a => a.Balance);
            var savingTotal = await SavingTotalAsync(date, cancellationToken);
            var stockTotal = stockTotals[i];
            result.Add(new AssetHistoryResponse(
                // "yyyy-MM": 2026-03 처럼 연-월 문자열 (MM은 두 자리 월). InvariantCulture: 서버 언어 설정과 상관없이 같은 모양
                date.ToString("yyyy-MM", CultureInfo.InvariantCulture), date, accountTotal, savingTotal, stockTotal, accountTotal + savingTotal + stockTotal));
        }
        return ServiceResult<List<AssetHistoryResponse>>.Ok(result);
    }

    public async Task<ServiceResult<AccountResponse>> CreateAsync(SaveAccountRequest request, CancellationToken cancellationToken)
    {
        if (await ValidateAsync(request, exceptId: null, cancellationToken) is { } error)
            return ServiceResult<AccountResponse>.Invalid(error.Field, error.Message);

        var now = DateTime.UtcNow;
        var account = new Account
        {
            // 소유자는 요청 값이 아니라 인증 정보에서 정한다. (CLAUDE.md 규칙)
            UserId = currentUser.Id ?? throw new InvalidOperationException("로그인한 사용자가 없습니다."),
            IsActive = true,
            CreatedAt = now,
        };
        Apply(account, request, now);
        db.Accounts.Add(account);
        if (!await TrySaveAsync(cancellationToken))
            return ServiceResult<AccountResponse>.Invalid(nameof(request.Name), DuplicateNameMessage);
        return ServiceResult<AccountResponse>.Ok(await GetResponseAsync(account.Id, cancellationToken));
    }

    public async Task<ServiceResult<AccountResponse>> UpdateAsync(int id, SaveAccountRequest request, CancellationToken cancellationToken)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (account is null) return ServiceResult<AccountResponse>.NotFound();
        if (await ValidateAsync(request, exceptId: id, cancellationToken) is { } error)
            return ServiceResult<AccountResponse>.Invalid(error.Field, error.Message);

        Apply(account, request, DateTime.UtcNow);
        if (!await TrySaveAsync(cancellationToken))
            return ServiceResult<AccountResponse>.Invalid(nameof(request.Name), DuplicateNameMessage);
        return ServiceResult<AccountResponse>.Ok(await GetResponseAsync(id, cancellationToken));
    }

    public async Task<ServiceResult<bool>> DeleteAsync(int id, CancellationToken cancellationToken)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (account is null) return ServiceResult<bool>.NotFound();

        // 거래가 있는 계좌를 지우면 그 거래가 어느 계좌 것이었는지 사라진다. 대신 사용 안 함으로 바꾸게 한다
        // 이체의 받는 계좌로 쓰인 경우도 같다 (결정 D34)
        if (await db.Transactions.AnyAsync(t => t.AccountId == id || t.ToAccountId == id, cancellationToken))
            return ServiceResult<bool>.Conflict("거래가 있는 계좌는 삭제할 수 없습니다. 더 이상 사용하지 않는 계좌로 바꾸세요.");
        // 저금 입금·출금에 연결된 계좌도 같다 (결정 D35)
        if (await db.SavingEntries.AnyAsync(e => e.AccountId == id, cancellationToken))
            return ServiceResult<bool>.Conflict("저금 기록이 연결된 계좌는 삭제할 수 없습니다. 더 이상 사용하지 않는 계좌로 바꾸세요.");
        // 주식 종목도 같다 (DB도 NoAction으로 막는다, 결정 D31)
        if (await db.Stocks.AnyAsync(s => s.AccountId == id, cancellationToken))
            return ServiceResult<bool>.Conflict("주식 종목이 있는 계좌는 삭제할 수 없습니다. 더 이상 사용하지 않는 계좌로 바꾸세요.");
        // 고정 지출의 결제 계좌도 같다 (결정 D40)
        if (await db.FixedExpenses.AnyAsync(f => f.AccountId == id, cancellationToken))
            return ServiceResult<bool>.Conflict("고정 지출에 연결된 계좌는 삭제할 수 없습니다. 고정 지출의 계좌를 먼저 바꾸세요.");

        db.Accounts.Remove(account);
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult<bool>.Ok(true);
    }

    // ---- 내부 도우미 ----

    // 거래·저금 기록에 새로 고른 계좌가 "내 계좌"이고 사용 중인지 확인한다. 문제가 없으면 null, 있으면 오류 문구.
    // 남의 계좌 Id는 Global Query Filter 때문에 찾지 못한다 → "찾을 수 없음" (카테고리와 같다)
    // TransactionService와 SavingService가 같은 규칙을 쓰도록 여기 한 곳에 둔다.
    // static: 객체(this) 없이 AccountService.SelectableErrorAsync(...)로 부른다. 그래서 db를 인자로 받는다
    // (이미 연결된 계좌를 그대로 두는 경우는 부르는 쪽에서 먼저 통과시킨다 — 사용 안 함 계좌의 옛 기록도 고칠 수 있게)
    internal static async Task<string?> SelectableErrorAsync(FinoraDbContext db, int accountId, CancellationToken cancellationToken)
    {
        var isActive = await db.Accounts
            .Where(a => a.Id == accountId)
            .Select(a => (bool?)a.IsActive)
            .FirstOrDefaultAsync(cancellationToken);
        if (isActive is null) return "계좌를 찾을 수 없습니다.";
        if (isActive == false) return "사용하지 않는 계좌입니다. 다른 계좌를 선택하세요.";
        return null;
    }

    // 계좌 → 응답. 잔액 = 기준 금액 + 기준일부터 asOf(보통 오늘)까지 이 계좌에 연결된 거래(수입은 더하고 지출·보낸 이체는 빼고 받은 이체는 더한다) (결정 D30, D34)
    //   + 이 계좌에 연결한 저금 출금은 더하고 입금은 뺀다 (결정 D35)
    //   + 증권 계좌라면 그 계좌 종목의 매수·매도·배당 (예수금, 결정 D31. 식은 StockCalculator.NetAmount와 같다)
    // - 기준일보다 앞선 거래: 이미 기준 금액에 들어 있다고 본다 (주식 거래도 같다. 보유수량 계산에는 그대로 들어간다)
    // - asOf 이후 거래(오늘 기준이면 내일 이후로 적은 거래): 아직 일어나지 않았으므로 그날이 되면 반영된다
    // Select 안의 db.Transactions...Sum은 계좌마다 쿼리를 따로 보내지 않고 SQL 하나의 서브쿼리(안쪽 SELECT)가 된다. 거래가 없으면 0
    // asOf: 어느 날짜 기준 잔액인지. 목록·총자산은 오늘, 자산 변화 그래프(GetHistoryAsync)는 각 달의 말일을 넘긴다 (결정 D36).
    //   잔액 식을 이 한 곳에만 두고 날짜만 바꿔 쓰므로, 자산 화면과 그래프의 계산 규칙이 어긋나지 않는다
    //   (C# 변수 asOf는 SQL 안에서 매개변수(@asOf)로 들어간다)
    private IQueryable<AccountResponse> ToResponses(IQueryable<Account> accounts, DateOnly asOf)
    {
        return accounts.Select(a => new AccountResponse(
            a.Id, a.Name, a.Type, a.OpeningBalance, a.OpeningDate, a.IsActive,
            a.OpeningBalance + db.Transactions
                .Where(t => t.AccountId == a.Id && t.Date >= a.OpeningDate && t.Date <= asOf)
                .Sum(t => t.Type == TransactionType.Income ? t.Amount : -t.Amount)
            // 이체(결정 D34): 위 식에서 보내는 계좌(AccountId)는 지출처럼 빠지고, 받는 계좌(ToAccountId)는 여기서 더해진다.
            // 기준일은 계좌마다 따로 본다: 받는 계좌의 기준일 전 이체는 받는 쪽 잔액에 반영하지 않는다
            + db.Transactions
                .Where(t => t.Type == TransactionType.Transfer && t.ToAccountId == a.Id && t.Date >= a.OpeningDate && t.Date <= asOf)
                .Sum(t => t.Amount)
            // 저금 입금·출금(결정 D35): 입금은 이 계좌에서 저금으로 옮긴 돈(−), 출금은 저금에서 이 계좌로 받은 돈(+).
            // 총자산에서는 계좌에서 빠진 만큼 저금이 늘어 두 번 세지 않는다. 기준일 ~ 오늘 범위는 거래와 같다
            + db.SavingEntries
                .Where(e => e.AccountId == a.Id && e.Date >= a.OpeningDate && e.Date <= asOf)
                .Sum(e => e.Type == SavingEntryType.Withdrawal ? e.Amount : -e.Amount)
            + db.StockTrades
                // 탐색 속성 t.Stock → SQL JOIN으로 종목의 계좌를 본다
                .Where(t => t.Stock.AccountId == a.Id && t.Date >= a.OpeningDate && t.Date <= asOf)
                // 매수 −(수량 × 단가 + 수수료) / 매도 +(수량 × 단가 − 수수료 − 세금) / 배당 +(배당금 − 세금 − 수수료)
                // 외화 종목은 항목마다 원화로 바꾼다: 거래금액 round(round(수량 × 단가) × 환율), 수수료·세금·배당금 각각 round(× 환율)
                // (StockCalculator.ToKrwTrade와 같은 식). 원화 종목은 환율이 null → 1이라 값이 그대로다
                // Math.Round(x, 2)는 PostgreSQL round(x, 2)로 바뀐다. numeric의 round는 사사오입이라 C#의 AwayFromZero와 같다
                .Sum(t => t.Type == StockTradeType.Buy
                    ? -(Math.Round(Math.Round(t.Quantity * t.Price, 2) * (t.ExchangeRate ?? 1), 2) + Math.Round(t.Fee * (t.ExchangeRate ?? 1), 2))
                    : t.Type == StockTradeType.Sell
                        ? Math.Round(Math.Round(t.Quantity * t.Price, 2) * (t.ExchangeRate ?? 1), 2)
                            - Math.Round(t.Fee * (t.ExchangeRate ?? 1), 2) - Math.Round(t.Tax * (t.ExchangeRate ?? 1), 2)
                        : Math.Round(t.Amount * (t.ExchangeRate ?? 1), 2)
                            - Math.Round(t.Tax * (t.ExchangeRate ?? 1), 2) - Math.Round(t.Fee * (t.ExchangeRate ?? 1), 2))));
    }

    private Task<AccountResponse> GetResponseAsync(int id, CancellationToken cancellationToken) =>
        ToResponses(db.Accounts.Where(a => a.Id == id), KoreaTime.Today(time)).SingleAsync(cancellationToken);

    // asOf까지의 저금 합계. SavingService.GetSummaryAsync의 totalBalance와 같은 식 (출금만 빼고 나머지 기록은 더한다)
    // 총자산(오늘)과 자산 변화 그래프(각 달 말일)가 같이 쓴다
    private Task<decimal> SavingTotalAsync(DateOnly asOf, CancellationToken cancellationToken) =>
        db.SavingEntries
            .Where(e => e.Date <= asOf)
            .SumAsync(e => e.Type == SavingEntryType.Withdrawal ? -e.Amount : e.Amount, cancellationToken);

    // 두 창에서 동시에 같은 이름을 저장하면 고유 인덱스가 막는다 → false (CategoryService.TrySaveAsync 설명 참고)
    private async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return false;
        }
    }

    private static void Apply(Account account, SaveAccountRequest request, DateTime now)
    {
        account.Name = request.Name.Trim();
        account.Type = request.Type!.Value;
        account.OpeningBalance = request.OpeningBalance!.Value;
        account.OpeningDate = request.OpeningDate!.Value;
        // ?? : 요청에 값이 없으면(null) 지금 값을 그대로 둔다
        account.IsActive = request.IsActive ?? account.IsActive;
        account.UpdatedAt = now;
    }

    // [Required] 같은 표시로 검사할 수 없는 규칙. 문제가 없으면 null
    private async Task<(string Field, string Message)?> ValidateAsync(SaveAccountRequest request, int? exceptId, CancellationToken cancellationToken)
    {
        var name = request.Name.Trim();
        if (name == "") return (nameof(request.Name), "계좌 이름을 입력하세요.");

        // 마이너스 통장이 있어서 음수도 받는다. Math.Abs: 부호를 뗀 크기로 범위를 확인한다
        var opening = request.OpeningBalance!.Value;
        if (Math.Abs(opening) > TransactionService.MaxAmount) return (nameof(request.OpeningBalance), "금액이 너무 큽니다.");
        if (opening != decimal.Round(opening, 2))
            return (nameof(request.OpeningBalance), "금액은 소수 둘째 자리까지 입력할 수 있습니다.");

        // 종목이 담긴 계좌를 은행·현금으로 바꾸면 "증권 계좌에만 종목" 규칙이 깨진다 (결정 D31)
        if (exceptId is { } id && request.Type != AccountType.Brokerage
            && await db.Stocks.AnyAsync(s => s.AccountId == id, cancellationToken))
            return (nameof(request.Type), "주식 종목이 있는 계좌는 증권 계좌로 두어야 합니다.");

        // 진행 중인 고정 지출이 쓰는 계좌를 "사용 안 함"으로 바꾸면 매달 그 계좌로 거래가 계속 적힌다 (결정 D40)
        if (exceptId is { } accountId && request.IsActive == false
            && await db.FixedExpenses.AnyAsync(f => f.AccountId == accountId && f.IsActive, cancellationToken))
            return (nameof(request.IsActive), "진행 중인 고정 지출에 연결된 계좌입니다. 고정 지출의 계좌를 바꾸거나 일시정지하세요.");

        if (request.OpeningDate!.Value > KoreaTime.Today(time))
            return (nameof(request.OpeningDate), "기준일은 오늘까지 선택할 수 있습니다.");
        if (DateRules.Error(request.OpeningDate.Value) is { } dateError)
            return (nameof(request.OpeningDate), dateError);

        // 거래를 입력할 때 이름으로 고르므로 내 계좌끼리는 이름이 겹치지 않게 한다 (DB 고유 인덱스도 막는다)
        if (await db.Accounts.AnyAsync(a => a.Name == name && a.Id != exceptId, cancellationToken))
            return (nameof(request.Name), DuplicateNameMessage);
        return null;
    }
}
