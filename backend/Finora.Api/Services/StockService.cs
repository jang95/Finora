using Finora.Api.Auth;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Finora.Api.DTOs;
using Finora.Api.Services.MarketData;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Finora.Api.Services;

// 주식 종목 등록·수정·삭제, 매수/매도/배당 기록, 계산 결과 조회 (결정 D31).
// db.Stocks·db.StockTrades·db.Accounts는 Global Query Filter로 항상 "현재 사용자 것"만 보인다 → 다른 사람의 Id는 404나 입력 오류가 된다.
// marketData: 자동 시세(공용 종가·환율, 결정 D37)를 읽는다
public class StockService(FinoraDbContext db, CurrentUser currentUser, TimeProvider time, MarketDataService marketData)
{
    // 등록할 때 비율을 비우면 쓰는 기본값(%): 키움 잔고 화면의 수수료율, 2026년 매도 세금(증권거래세 + 농어촌특별세)
    public const decimal DefaultFeeRate = 0.015m;
    public const decimal DefaultSellTaxRate = 0.20m;

    // 외화 종목의 기본 비율(%). 해외주식 수수료는 증권사·이벤트마다 달라서(키움 기본 0.25%) 종목 등록 때 고치게 한다.
    // 미국 주식은 국내 증권거래세가 없어서 매도 세금 0 (양도소득세는 연간 합산이라 종목 평가손익에 넣지 않는다)
    public const decimal DefaultForeignFeeRate = 0.25m;
    public const decimal DefaultForeignSellTaxRate = 0m;

    private const string Krw = "KRW";

    // 받을 수 있는 통화. 화면의 선택 목록과 같다
    private static readonly HashSet<string> SupportedCurrencies = [Krw, "USD", "JPY", "EUR", "CNY", "HKD"];

    private const string DuplicateNameMessage = "이 계좌에 같은 이름의 종목이 이미 있습니다.";

    // 배당 수입의 기본 카테고리 이름 (DefaultCategories, Migration AddStockDividendIncome이 넣는다)
    private const string DividendCategoryName = "배당";

    // 목록: 계좌별로, 그 안에서는 등록한 순서
    public async Task<List<StockResponse>> GetAllAsync(CancellationToken cancellationToken)
    {
        // Include: 탐색 속성(Account)을 JOIN으로 같이 불러온다. 빠뜨리면 stock.Account가 비어 있다
        // AsNoTracking: 읽기만 할 때 쓴다. EF Core가 "나중에 바뀌었는지" 지켜보는 준비를 하지 않아 조금 가볍다
        var stocks = await db.Stocks
            .AsNoTracking()
            .Include(s => s.Account)
            .OrderBy(s => s.AccountId).ThenBy(s => s.Id)
            .ToListAsync(cancellationToken);

        // 거래를 종목마다 따로 조회하지 않고 한 번에 가져와 C#에서 종목별로 나눈다 (쿼리 1번)
        // ToLookup: 키(StockId) → 그 키의 목록. 거래가 없는 종목은 빈 목록이 나온다 (Dictionary와 달리 없는 키도 오류가 아니다)
        var trades = (await db.StockTrades.AsNoTracking().ToListAsync(cancellationToken)).ToLookup(t => t.StockId);
        // 자동 시세도 종목마다 따로 읽지 않고 한 번에 가져온다
        var quotes = await LoadQuotesAsync(stocks, cancellationToken);

        return stocks.Select(s => ToResponse(s, trades[s.Id], quotes)).ToList();
    }

    // 투자 화면 합계. 종목별 계산(GetAllAsync)을 그대로 더한다 → 종목 목록과 합계가 어긋나지 않는다
    public async Task<StockSummaryResponse> GetSummaryAsync(CancellationToken cancellationToken)
    {
        var stocks = await GetAllAsync(cancellationToken);
        var holdings = stocks.Where(s => s.Quantity > 0).ToList();
        var priced = holdings.Where(s => s.MarketValue is not null).ToList();

        var pricedCost = priced.Sum(s => s.CostBasis);
        var unrealized = priced.Sum(s => s.UnrealizedProfit!.Value);
        // 수익률 = 평가손익 ÷ 매입금액 × 100 (StockCalculator와 같은 식, 같은 반올림)
        decimal? returnRate = pricedCost == 0 ? null : Math.Round(unrealized / pricedCost * 100, 2, MidpointRounding.AwayFromZero);

        return new StockSummaryResponse(
            // ?? : 현재가가 없으면(null) 매입금액으로 센다
            holdings.Sum(s => s.MarketValue ?? s.CostBasis),
            holdings.Sum(s => s.CostBasis),
            unrealized,
            returnRate,
            stocks.Sum(s => s.RealizedProfit),
            stocks.Sum(s => s.DividendIncome),
            holdings.Count - priced.Count);
    }

    // 날짜마다 "그날 보유한 주식의 매입금액(원화)" 합계 (자산 변화 그래프, 결정 D36).
    // 과거 시세는 저장하지 않으므로 평가금액 대신 매입금액(이동평균 매입가 × 보유수량)을 쓴다.
    // 외화 종목은 거래 시점 환율로 바꾼 원화 매입금액이다 (ToResponse의 외화 계산과 같은 StockCalculator.ToKrw → Calculate)
    // 종목·거래를 한 번씩만 읽고, 날짜마다 "그날까지의 거래"만 골라 C#에서 다시 계산한다 (날짜 수만큼 DB를 부르지 않는다)
    public async Task<List<decimal>> GetCostBasisHistoryAsync(IReadOnlyList<DateOnly> dates, CancellationToken cancellationToken)
    {
        if (dates.Count == 0) return [];
        var lastDate = dates.Max();
        var stocks = await db.Stocks.AsNoTracking().ToListAsync(cancellationToken);
        var trades = (await db.StockTrades.AsNoTracking().Where(t => t.Date <= lastDate).ToListAsync(cancellationToken))
            .ToLookup(t => t.StockId);

        return dates.Select(date => stocks.Sum(stock =>
        {
            var until = trades[stock.Id].Where(t => t.Date <= date);
            // 매입금액에는 현재가·비율이 쓰이지 않아서 null과 아무 비율이나 넘긴다. 원화 종목은 ToKrw를 거쳐도 값이 그대로다
            return StockCalculator.Calculate(StockCalculator.ToKrw(until), null, new StockCostRates(stock.FeeRate, stock.SellTaxRate)).CostBasis;
        })).ToList();
    }

    public async Task<ServiceResult<StockResponse>> CreateAsync(SaveStockRequest request, CancellationToken cancellationToken)
    {
        if (await ValidateAsync(request, existing: null, cancellationToken) is { } error)
            return ServiceResult<StockResponse>.Invalid(error.Field, error.Message);

        var now = DateTime.UtcNow;
        var stock = new Stock
        {
            // 소유자는 요청 값이 아니라 인증 정보에서 정한다. (CLAUDE.md 규칙)
            UserId = currentUser.Id ?? throw new InvalidOperationException("로그인한 사용자가 없습니다."),
            // 비율을 비워 보내면 쓰는 기본값. 외화 종목은 국내 주식과 수수료·세금이 달라서 따로 둔다
            FeeRate = IsKrw(request.Currency) ? DefaultFeeRate : DefaultForeignFeeRate,
            SellTaxRate = IsKrw(request.Currency) ? DefaultSellTaxRate : DefaultForeignSellTaxRate,
            CreatedAt = now,
        };
        Apply(stock, request, now);
        db.Stocks.Add(stock);
        if (!await TrySaveAsync(cancellationToken))
            return ServiceResult<StockResponse>.Invalid(nameof(request.Name), DuplicateNameMessage);
        return ServiceResult<StockResponse>.Ok(await GetResponseAsync(stock.Id, cancellationToken));
    }

    public async Task<ServiceResult<StockResponse>> UpdateAsync(int id, SaveStockRequest request, CancellationToken cancellationToken)
    {
        // 종목 수정도 거래 등록과 같은 잠금을 쓴다: "거래가 없으면 통화·계좌를 바꿀 수 있다"를 확인하는 사이에
        // 첫 거래가 들어와서, 원화 종목에 환율 있는 거래가 생기는 일을 막는다
        await using var dbTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockStockAsync(id, cancellationToken);
        var stock = await db.Stocks.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (stock is null) return ServiceResult<StockResponse>.NotFound();
        if (await ValidateAsync(request, stock, cancellationToken) is { } error)
            return ServiceResult<StockResponse>.Invalid(error.Field, error.Message);

        Apply(stock, request, DateTime.UtcNow);
        if (!await TrySaveAsync(cancellationToken))
            return ServiceResult<StockResponse>.Invalid(nameof(request.Name), DuplicateNameMessage);
        await dbTransaction.CommitAsync(cancellationToken);
        return ServiceResult<StockResponse>.Ok(await GetResponseAsync(id, cancellationToken));
    }

    // 종목을 지우면 거래내역도 함께 지워진다 (DB Cascade, FinoraDbContext 설명 참고).
    // 배당과 함께 기록한 가계부 수입은 Cascade로 지워지지 않으므로(연결만 끊긴다) 여기서 같이 지운다 (SavingService.DeleteAsync와 같음)
    public async Task<ServiceResult<bool>> DeleteAsync(int id, CancellationToken cancellationToken)
    {
        var stock = await db.Stocks.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (stock is null) return ServiceResult<bool>.NotFound();

        var linkedTransactions = await db.StockTrades
            .Where(t => t.StockId == id && t.Transaction != null)
            .Select(t => t.Transaction!)
            .ToListAsync(cancellationToken);
        db.Transactions.RemoveRange(linkedTransactions);
        db.Stocks.Remove(stock);
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult<bool>.Ok(true);
    }

    // 종목 하나 + 거래내역 (최근 거래 먼저). 내 종목이 아니면 404
    public async Task<ServiceResult<StockDetailResponse>> GetAsync(int id, CancellationToken cancellationToken)
    {
        if (!await db.Stocks.AnyAsync(s => s.Id == id, cancellationToken)) return ServiceResult<StockDetailResponse>.NotFound();

        var stock = await GetResponseAsync(id, cancellationToken);
        // ThenInclude: Include로 불러온 것(배당 수입 거래)의 탐색 속성(카테고리)을 한 단계 더 JOIN한다
        var trades = await db.StockTrades.AsNoTracking()
            .Include(t => t.Transaction).ThenInclude(x => x!.Category)
            .Where(t => t.StockId == id)
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.Id)
            .ToListAsync(cancellationToken);
        return ServiceResult<StockDetailResponse>.Ok(new StockDetailResponse(stock, trades.Select(ToTradeResponse).ToList()));
    }

    public async Task<ServiceResult<StockTradeResponse>> CreateTradeAsync(int stockId, SaveStockTradeRequest request, CancellationToken cancellationToken)
    {
        // 확인 → 저장 사이에 같은 종목의 다른 요청이 끼어들지 못하게 잠근다 (LockStockAsync 설명 참고).
        // 종목은 잠근 "뒤에" 읽는다. 먼저 읽으면 그사이 바뀐 통화(종목 수정)를 모르고 지난 통화로 검사할 수 있다
        await using var dbTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockStockAsync(stockId, cancellationToken);
        var stock = await db.Stocks.FirstOrDefaultAsync(s => s.Id == stockId, cancellationToken);
        if (stock is null) return ServiceResult<StockTradeResponse>.NotFound();

        // 아직 저장하지 않은 새 거래는 Id가 없다. 같은 날 거래 중 "맨 마지막에 입력한 것"으로 보도록 가장 큰 Id를 임시로 준다
        var candidate = new StockTrade { Id = int.MaxValue, StockId = stockId };
        if (await CheckTradeAsync(candidate, request, stock.Currency, cancellationToken) is { } error)
            return ServiceResult<StockTradeResponse>.Invalid(error.Field, error.Message);

        var now = DateTime.UtcNow;
        var trade = new StockTrade { UserId = stock.UserId, StockId = stockId, CreatedAt = now };
        CopyTradeValues(candidate, trade, now);
        if (await SyncDividendIncomeAsync(trade, stock.Name, request, recordByDefault: true, now, cancellationToken) is { } incomeError)
            return ServiceResult<StockTradeResponse>.Invalid(nameof(request.CategoryId), incomeError);
        db.StockTrades.Add(trade);
        await db.SaveChangesAsync(cancellationToken);
        // Commit: 여기까지의 변경을 확정하고 잠금을 푼다. Commit 전에 return하면 await using이 취소(Rollback)한다
        await dbTransaction.CommitAsync(cancellationToken);
        return ServiceResult<StockTradeResponse>.Ok(await ToSavedTradeResponseAsync(trade, cancellationToken));
    }

    public async Task<ServiceResult<StockTradeResponse>> UpdateTradeAsync(int stockId, int tradeId, SaveStockTradeRequest request, CancellationToken cancellationToken)
    {
        await using var dbTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // 남의 종목 Id면 잠글 줄이 없어서(Global Query Filter 밖이지만 Id로만 잠근다) 아무것도 잠기지 않고, 아래에서 404가 된다
        await LockStockAsync(stockId, cancellationToken);
        // 종목 Id와 거래 Id가 서로 맞아야 한다 (다른 종목의 거래 Id를 섞어 보내면 404)
        var trade = await db.StockTrades
            .Include(t => t.Transaction)
            .Include(t => t.Stock)
            .FirstOrDefaultAsync(t => t.Id == tradeId && t.StockId == stockId, cancellationToken);
        if (trade is null) return ServiceResult<StockTradeResponse>.NotFound();

        // 고친 값을 바로 trade에 넣지 않고 복사본(candidate)으로 먼저 확인한다. 확인에 실패하면 원래 거래는 그대로다
        var candidate = new StockTrade { Id = tradeId, StockId = stockId };
        if (await CheckTradeAsync(candidate, request, trade.Stock.Currency, cancellationToken) is { } error)
            return ServiceResult<StockTradeResponse>.Invalid(error.Field, error.Message);

        // "가계부 수입으로도 기록"을 보내지 않았을 때의 기본값: 지금 연결 상태를 유지한다.
        // 가계부에서 수입을 지웠거나 처음에 끄고 기록했으면, 수정할 때 몰래 다시 생기지 않게 한다. 매수·매도를 배당으로 바꾸면 켬
        var recordByDefault = trade.Type != StockTradeType.Dividend || trade.TransactionId is not null;
        var now = DateTime.UtcNow;
        CopyTradeValues(candidate, trade, now);
        // 실패해서 여기서 돌아가도 SaveChanges를 부르지 않으므로, 위에서 바꾼 값은 DB에 저장되지 않는다
        if (await SyncDividendIncomeAsync(trade, trade.Stock.Name, request, recordByDefault, now, cancellationToken) is { } incomeError)
            return ServiceResult<StockTradeResponse>.Invalid(nameof(request.CategoryId), incomeError);
        await db.SaveChangesAsync(cancellationToken);
        await dbTransaction.CommitAsync(cancellationToken);
        return ServiceResult<StockTradeResponse>.Ok(await ToSavedTradeResponseAsync(trade, cancellationToken));
    }

    public async Task<ServiceResult<bool>> DeleteTradeAsync(int stockId, int tradeId, CancellationToken cancellationToken)
    {
        await using var dbTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockStockAsync(stockId, cancellationToken);
        var trade = await db.StockTrades.Include(t => t.Transaction).FirstOrDefaultAsync(t => t.Id == tradeId && t.StockId == stockId, cancellationToken);
        if (trade is null) return ServiceResult<bool>.NotFound();

        // 매수를 지우면 그 뒤의 매도가 "가진 것보다 많이 판 것"이 될 수 있다 → 지우지 않고 409로 알려준다
        var rest = await db.StockTrades.AsNoTracking().Where(t => t.StockId == stockId && t.Id != tradeId).ToListAsync(cancellationToken);
        if (StockCalculator.FindOversell(rest) is { } oversell)
            return ServiceResult<bool>.Conflict($"이 거래를 지우면 {KoreanDate(oversell.Date)} 매도 수량이 그날 보유수량보다 많아집니다. 매도 거래를 먼저 고치거나 지우세요.");

        // 배당과 함께 기록한 가계부 수입도 같이 지운다
        if (trade.Transaction is not null) db.Transactions.Remove(trade.Transaction);
        db.StockTrades.Remove(trade);
        await db.SaveChangesAsync(cancellationToken);
        await dbTransaction.CommitAsync(cancellationToken);
        return ServiceResult<bool>.Ok(true);
    }

    // ---- 내부 도우미 ----

    // 오류 문구의 날짜: 화면과 같은 한국어 표기. 2026-07-02 → "2026년 7월 2일"
    private static string KoreanDate(DateOnly date) => $"{date.Year}년 {date.Month}월 {date.Day}일";

    // 종목 한 줄을 잠근다 (PostgreSQL SELECT ... FOR UPDATE). 트랜잭션 안에서만 의미가 있고, Commit/Rollback 때 풀린다.
    // 왜: 10주를 가진 채 "10주 매도"를 두 번 빨리 누르면, 두 요청이 모두 "10주 있음"을 읽고 통과해 -10주가 될 수 있다.
    //   먼저 온 요청이 잠그면 두 번째 요청은 Commit까지 기다렸다가 저장된 매도를 보고 "보유수량보다 많음"으로 거절된다.
    // SqlQuery<int>: 결과 열 이름이 "Value"인 숫자 목록을 읽는다. {stockId}는 문자열로 붙지 않고 SQL 매개변수로 들어간다(SQL 주입 방지)
    private async Task LockStockAsync(int stockId, CancellationToken cancellationToken) =>
        await db.Database
            .SqlQuery<int>($"SELECT \"Id\" AS \"Value\" FROM \"Stocks\" WHERE \"Id\" = {stockId} FOR UPDATE")
            .ToListAsync(cancellationToken);

    // 배당 ↔ 가계부 수입을 맞춘다 (결정 D31). 문제가 없으면 null, 카테고리가 틀렸으면 오류 문구
    // - 배당 + 함께 기록(기본 켬) + 세후 금액이 0보다 큼 → 수입 거래를 만들거나 고친다 (날짜·세후 금액·카테고리·메모)
    // - 그 밖(매수·매도로 바꿈, 함께 기록 끔) → 연결된 수입 거래가 있으면 지운다
    // 수입 거래의 계좌(AccountId)는 비워 둔다: 배당금은 이미 증권 계좌 예수금에 들어가서, 계좌에도 더하면 두 번 센다
    private async Task<string?> SyncDividendIncomeAsync(StockTrade trade, string stockName, SaveStockTradeRequest request, bool recordByDefault, DateTime now, CancellationToken cancellationToken)
    {
        // 가계부는 원화로 적는다. 외화 배당은 받은 날 환율로 바꾼 금액 (원화 종목은 그대로)
        var afterTax = StockCalculator.NetAmountKrw(trade);
        var wantsIncome = trade.Type == StockTradeType.Dividend && (request.RecordAsIncome ?? recordByDefault) && afterTax > 0;
        if (!wantsIncome)
        {
            if (trade.Transaction is not null)
            {
                db.Transactions.Remove(trade.Transaction);
                trade.Transaction = null;
            }
            return null;
        }

        // 카테고리: 요청한 것 → 지금 연결된 수입의 카테고리 → 내 "배당" 수입 카테고리 순서로 정한다
        var category = await ResolveDividendCategoryAsync(request.CategoryId ?? trade.Transaction?.CategoryId, cancellationToken);
        if (category.Error is not null) return category.Error;

        // ??= : 왼쪽이 null일 때만 오른쪽 값을 넣는다 (처음 기록할 때만 새 거래를 만든다)
        trade.Transaction ??= new Transaction { UserId = trade.UserId, Type = TransactionType.Income, CreatedAt = now };
        // 가계부에서 이 거래를 지출로 바꿨더라도 배당은 항상 수입이다 (지출로 남으면 통계가 배당을 지출로 센다)
        trade.Transaction.Type = TransactionType.Income;
        trade.Transaction.Date = trade.Date;
        trade.Transaction.Amount = afterTax;
        trade.Transaction.CategoryId = category.Id!.Value;
        trade.Transaction.Memo = trade.Memo ?? $"{stockName} {DividendCategoryName}";
        trade.Transaction.UpdatedAt = now;
        return null;
    }

    // 배당 수입의 카테고리. SavingService.ResolveIncomeCategoryAsync와 같은 확인 (요청한 Id가 내 수입 카테고리인지, 없으면 기본값)
    private async Task<(int? Id, string? Error)> ResolveDividendCategoryAsync(int? categoryId, CancellationToken cancellationToken)
    {
        if (categoryId is not null)
        {
            var type = await db.Categories
                .Where(c => c.Id == categoryId)
                .Select(c => (CategoryType?)c.Type)
                .FirstOrDefaultAsync(cancellationToken);
            if (type is null) return (null, "카테고리를 찾을 수 없습니다.");
            if (type != CategoryType.Income) return (null, "배당은 수입 카테고리를 선택하세요.");
            return (categoryId, null);
        }

        var defaultId = await db.Categories
            .Where(c => c.Type == CategoryType.Income && c.ParentId == null && c.Name == DividendCategoryName)
            .Select(c => (int?)c.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return defaultId is null
            ? (null, $"\"{DividendCategoryName}\" 수입 카테고리가 없습니다. 수입 카테고리를 선택하세요.")
            : (defaultId, null);
    }

    // 저장한 거래 → 응답. 카테고리 이름을 보여주려고 연결된 수입 거래의 카테고리를 불러온다
    // Reference(...).LoadAsync: 이미 가진 엔티티의 탐색 속성 하나만 나중에 따로 불러온다 (Include를 못 쓴 경우)
    private async Task<StockTradeResponse> ToSavedTradeResponseAsync(StockTrade trade, CancellationToken cancellationToken)
    {
        if (trade.Transaction is not null)
            await db.Entry(trade.Transaction).Reference(t => t.Category).LoadAsync(cancellationToken);
        return ToTradeResponse(trade);
    }

    // 요청 값을 검사하고 candidate에 채운다. 그다음 "이 거래가 들어간 뒤의 거래 목록"으로 보유수량을 넘겨 파는지 확인한다.
    // 문제가 없으면 null
    private async Task<(string Field, string Message)?> CheckTradeAsync(StockTrade candidate, SaveStockTradeRequest request, string currency, CancellationToken cancellationToken)
    {
        if (ValidateTrade(request, candidate, currency) is { } error) return error;

        // 이 거래를 뺀 나머지 + 이 거래(새 값). 수정이면 같은 Id의 옛 값 대신 새 값이 들어간다
        var trades = await db.StockTrades.AsNoTracking()
            .Where(t => t.StockId == candidate.StockId && t.Id != candidate.Id)
            .ToListAsync(cancellationToken);
        trades.Add(candidate);

        return StockCalculator.FindOversell(trades) switch
        {
            null => null,
            // 이 매도 자체가 보유수량보다 많다
            { } bad when bad.Id == candidate.Id => (nameof(request.Quantity), "그날 보유한 수량보다 많이 팔 수 없습니다."),
            // 이 거래(예: 매수 날짜·수량)를 바꿨더니 뒤의 다른 매도가 보유수량보다 많아진다
            { } bad => (nameof(request.Quantity), $"이렇게 바꾸면 {KoreanDate(bad.Date)} 매도 수량이 그날 보유수량보다 많아집니다."),
        };
    }

    // 종류별 입력 규칙. 쓰지 않는 칸(배당의 수량·단가, 매수·매도의 배당금)은 0으로 둔다
    private (string Field, string Message)? ValidateTrade(SaveStockTradeRequest request, StockTrade candidate, string currency)
    {
        var date = request.Date!.Value;
        // 앞으로의 거래를 미리 적으면 오늘 보유수량에 바로 들어가 버린다. 일어난 거래만 적는다
        if (date > KoreaTime.Today(time)) return (nameof(request.Date), "거래일은 오늘까지 선택할 수 있습니다.");
        if (DateRules.Error(date) is { } dateError) return (nameof(request.Date), dateError);

        var type = request.Type!.Value;
        decimal quantity = 0, price = 0, amount = 0;
        if (type == StockTradeType.Dividend)
        {
            if (request.Amount is not { } dividend) return (nameof(request.Amount), "배당금을 입력하세요.");
            if (MoneyError(dividend, mustBePositive: true) is { } amountError) return (nameof(request.Amount), amountError);
            amount = dividend;
        }
        else
        {
            if (request.Quantity is not { } q) return (nameof(request.Quantity), "수량을 입력하세요.");
            if (q <= 0) return (nameof(request.Quantity), "수량은 0보다 커야 합니다.");
            // >= : DB 칸 numeric(18,6)은 999,999,999,999.999999까지라 1조 정확히는 들어가지 않는다
            if (q >= TransactionService.MaxAmount) return (nameof(request.Quantity), "수량이 너무 큽니다.");
            // 소수 주(해외 소수점 거래)를 위해 소수 여섯째 자리까지 (DB numeric(18,6))
            if (q != decimal.Round(q, 6)) return (nameof(request.Quantity), "수량은 소수 여섯째 자리까지 입력할 수 있습니다.");

            if (request.Price is not { } p) return (nameof(request.Price), "단가를 입력하세요.");
            if (p <= 0) return (nameof(request.Price), "단가는 0보다 커야 합니다.");
            if (p >= TransactionService.MaxAmount) return (nameof(request.Price), "단가가 너무 큽니다.");
            if (p != decimal.Round(p, 6)) return (nameof(request.Price), "단가는 소수 여섯째 자리까지 입력할 수 있습니다.");
            // 거래 금액(수량 × 단가)도 상한 안이어야 한다
            if (q * p > TransactionService.MaxAmount) return (nameof(request.Quantity), "거래 금액이 너무 큽니다.");
            (quantity, price) = (q, p);
        }

        var fee = request.Fee ?? 0;
        var tax = request.Tax ?? 0;
        if (MoneyError(fee, mustBePositive: false) is { } feeError) return (nameof(request.Fee), feeError);
        if (MoneyError(tax, mustBePositive: false) is { } taxError) return (nameof(request.Tax), taxError);
        // 매수에는 세금이 없다 (증권거래세는 팔 때만). 받으면 저장만 되고 예수금·손익 어디에도 안 들어가 숫자가 어긋난다
        if (type == StockTradeType.Buy && tax != 0) return (nameof(request.Tax), "매수에는 세금을 입력하지 않습니다.");
        if (type == StockTradeType.Dividend && tax + fee > amount) return (nameof(request.Tax), "세금이 배당금보다 클 수 없습니다.");

        // 외화 종목은 그 거래의 환율이 있어야 예수금(원화)을 계산할 수 있다. 원화 종목은 환율을 저장하지 않는다
        decimal? exchangeRate = null;
        if (!IsKrw(currency))
        {
            if (request.ExchangeRate is not { } rate) return (nameof(request.ExchangeRate), "거래 환율을 입력하세요.");
            if (ExchangeRateError(rate) is { } rateError) return (nameof(request.ExchangeRate), rateError);
            // 원화로 바꾼 거래 금액도 상한 안이어야 한다 (가계부 금액·계좌 잔액이 원화라서)
            var foreignAmount = type == StockTradeType.Dividend ? amount : quantity * price;
            if (foreignAmount * rate >= TransactionService.MaxAmount) return (nameof(request.ExchangeRate), "원화로 바꾼 거래 금액이 너무 큽니다.");
            exchangeRate = rate;
        }

        candidate.Date = date;
        candidate.Type = type;
        candidate.ExchangeRate = exchangeRate;
        candidate.Quantity = quantity;
        candidate.Price = price;
        candidate.Amount = amount;
        candidate.Fee = fee;
        candidate.Tax = tax;
        candidate.Memo = string.IsNullOrWhiteSpace(request.Memo) ? null : request.Memo.Trim();
        return null;
    }

    // 원 단위 금액(배당금·수수료·세금) 공통 규칙. 문제가 없으면 null
    private static string? MoneyError(decimal value, bool mustBePositive) => value switch
    {
        <= 0 when mustBePositive => "금액은 0보다 커야 합니다.",
        < 0 => "금액은 0 이상이어야 합니다.",
        > TransactionService.MaxAmount => "금액이 너무 큽니다.",
        _ when value != decimal.Round(value, 2) => "금액은 소수 둘째 자리까지 입력할 수 있습니다.",
        _ => null,
    };

    // 확인을 마친 값(candidate)을 저장할 거래에 옮긴다
    private static void CopyTradeValues(StockTrade from, StockTrade to, DateTime now)
    {
        to.Date = from.Date;
        to.Type = from.Type;
        to.Quantity = from.Quantity;
        to.Price = from.Price;
        to.Amount = from.Amount;
        to.Fee = from.Fee;
        to.Tax = from.Tax;
        to.Memo = from.Memo;
        to.ExchangeRate = from.ExchangeRate;
        to.UpdatedAt = now;
    }

    private static StockTradeResponse ToTradeResponse(StockTrade t) => new(
        t.Id, t.Date, t.Type, t.Quantity, t.Price, t.Amount, t.Fee, t.Tax, t.Memo, StockCalculator.NetAmountKrw(t),
        t.TransactionId, t.Transaction?.CategoryId, t.Transaction?.Category?.Name, t.ExchangeRate);


    // 자동 시세를 쓰는 종목에 필요한 공용 시세를 한 번에 읽는다 (종목코드 목록 + 환율이 필요한지)
    private async Task<MarketQuotes> LoadQuotesAsync(IReadOnlyCollection<Stock> stocks, CancellationToken cancellationToken)
    {
        var auto = stocks.Where(s => s.PriceSource == PriceSource.Auto).ToList();
        if (auto.Count == 0) return MarketQuotes.Empty;
        var codes = auto.Where(s => IsKrw(s.Currency) && s.Symbol is not null).Select(s => NormalizeCode(s.Symbol!)).Distinct().ToList();
        return await marketData.GetQuotesAsync(codes, needRates: auto.Any(s => !IsKrw(s.Currency)), cancellationToken);
    }

    // 계산에 쓸 현재가·환율 (결정 D37). 직접 입력/자동 시세를 고르는 곳은 여기 한 곳뿐이다 → 목록·상세·합계·총자산이 같은 값을 쓴다
    // 자동인데 공용 값이 없으면 직접 입력해 둔 값을 쓴다
    private record PriceInfo(decimal? Price, DateTime? PriceUpdatedAt, DateOnly? PriceDate, decimal? ExchangeRate, DateOnly? ExchangeRateDate);

    private static PriceInfo EffectivePrice(Stock stock, MarketQuotes quotes)
    {
        var manual = new PriceInfo(stock.CurrentPrice, stock.PriceUpdatedAt, null, stock.CurrentExchangeRate, null);
        if (stock.PriceSource != PriceSource.Auto) return manual;

        if (IsKrw(stock.Currency))
        {
            // 원화 종목: 현재가 = 공용 전일 종가. "언제 값인지"는 종가 기준일(PriceDate)과 서버가 받은 시각
            return stock.Symbol is not null && quotes.Securities.TryGetValue(NormalizeCode(stock.Symbol), out var security)
                ? manual with { Price = security.ClosePrice, PriceUpdatedAt = security.UpdatedAt, PriceDate = security.PriceDate }
                : manual;
        }
        // 외화 종목: 현재가는 직접 입력, 지금 환율 = 공용 최근 환율
        return quotes.Rates.TryGetValue(stock.Currency, out var rate)
            ? manual with { ExchangeRate = rate.Rate, ExchangeRateDate = rate.RateDate }
            : manual;
    }

    // 종목코드 비교용: 앞뒤 공백 제거 + 대문자 (공용 목록의 Code와 같은 모양)
    private static string NormalizeCode(string symbol) => symbol.Trim().ToUpperInvariant();

    // 종목 + 그 거래 → 응답. 보유수량·손익은 저장하지 않고 여기서 매번 계산한다 (결정 D31)
    private static StockResponse ToResponse(Stock stock, IEnumerable<StockTrade> trades, MarketQuotes quotes)
    {
        var rates = new StockCostRates(stock.FeeRate, stock.SellTaxRate);
        var list = trades.ToList();
        var price = EffectivePrice(stock, quotes);
        // 종목 통화 그대로 계산: 보유수량·평균매수가 (외화면 달러 등 기준 손익도)
        var native = StockCalculator.Calculate(list, price.Price, rates, CurrencyDecimals(stock.Currency));
        if (IsKrw(stock.Currency))
        {
            return new StockResponse(
                stock.Id, stock.AccountId, stock.Account.Name, stock.Name, stock.Symbol,
                price.Price, price.PriceUpdatedAt, stock.FeeRate, stock.SellTaxRate,
                native.Quantity, native.AveragePrice, native.CostBasis, native.RealizedProfit, native.DividendIncome,
                native.MarketValue, native.UnrealizedProfit, native.ReturnRate,
                PriceSource: stock.PriceSource, PriceDate: price.PriceDate);
        }

        // 외화 종목: 거래를 그때 환율로 원화로 바꿔 한 번 더 계산한다 → 매입금액·손익이 원화(환차익 포함)
        // 원화 현재가 = 외화 현재가 × 지금 환율. 둘 중 하나라도 모르면 평가하지 않는다
        var krwPrice = price.Price * price.ExchangeRate;
        var krw = StockCalculator.Calculate(StockCalculator.ToKrw(list), krwPrice, rates);
        // 매입환율 = 원화 매입금액 ÷ 외화 매입금액. 다 팔았으면(0) 없음
        decimal? averageRate = native.CostBasis == 0 ? null : Math.Round(krw.CostBasis / native.CostBasis, 4, MidpointRounding.AwayFromZero);
        return new StockResponse(
            stock.Id, stock.AccountId, stock.Account.Name, stock.Name, stock.Symbol,
            price.Price, price.PriceUpdatedAt, stock.FeeRate, stock.SellTaxRate,
            native.Quantity, native.AveragePrice, krw.CostBasis, krw.RealizedProfit, krw.DividendIncome,
            krwPrice is null ? null : krw.MarketValue,
            krwPrice is null ? null : krw.UnrealizedProfit,
            krwPrice is null ? null : krw.ReturnRate,
            stock.Currency, price.ExchangeRate, averageRate, native.UnrealizedProfit, native.ReturnRate,
            stock.PriceSource, ExchangeRateDate: price.ExchangeRateDate);
    }

    private async Task<StockResponse> GetResponseAsync(int id, CancellationToken cancellationToken)
    {
        var stock = await db.Stocks.AsNoTracking().Include(s => s.Account).SingleAsync(s => s.Id == id, cancellationToken);
        var trades = await db.StockTrades.AsNoTracking().Where(t => t.StockId == id).ToListAsync(cancellationToken);
        return ToResponse(stock, trades, await LoadQuotesAsync([stock], cancellationToken));
    }

    // 같은 계좌에 같은 이름을 동시에 저장하면 고유 인덱스가 막는다 → false (CategoryService.TrySaveAsync 설명 참고)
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

    private static void Apply(Stock stock, SaveStockRequest request, DateTime now)
    {
        stock.AccountId = request.AccountId!.Value;
        stock.Name = request.Name.Trim();
        // 공백만 적었으면 없는 것(null)으로 저장한다
        stock.Symbol = string.IsNullOrWhiteSpace(request.Symbol) ? null : request.Symbol.Trim();
        // 현재가가 바뀔 때만 "언제 기준 가격인지"를 새로 적는다. 이름만 고쳐도 시각이 바뀌면 헷갈린다
        // 비워 보내면 지금 통화 유지 (등록이면 Stock의 기본값 KRW)
        stock.Currency = EffectiveCurrency(request, stock);
        // 비워 보내면 지금 설정 유지 (등록이면 Stock의 기본값 Manual)
        stock.PriceSource = request.PriceSource ?? stock.PriceSource;
        var isKrw = IsKrw(stock.Currency);
        var auto = stock.PriceSource == PriceSource.Auto;
        // 원화 종목은 환율이 없다 (보내도 버린다)
        var currentRate = isKrw ? null : request.CurrentExchangeRate;
        var currentPrice = request.CurrentPrice;
        // 자동 시세가 대신하는 칸은 요청 값을 무시하고 저장된 값(공용 값이 없을 때 쓰는 직접 입력값)을 그대로 둔다 (결정 D37).
        // 화면이 응답의 자동 값을 그대로 다시 보내도 직접 입력값으로 저장되지 않는다
        if (auto && isKrw) currentPrice = stock.CurrentPrice;
        if (auto && !isKrw) currentRate = stock.CurrentExchangeRate;
        // 현재가나 환율이 바뀔 때만 "언제 기준 가격인지"를 새로 적는다
        if (stock.CurrentPrice != currentPrice || stock.CurrentExchangeRate != currentRate)
        {
            stock.CurrentPrice = currentPrice;
            stock.CurrentExchangeRate = currentRate;
            stock.PriceUpdatedAt = currentPrice is null ? null : now;
        }
        stock.FeeRate = request.FeeRate ?? stock.FeeRate;
        stock.SellTaxRate = request.SellTaxRate ?? stock.SellTaxRate;
        stock.UpdatedAt = now;
    }

    // [Required] 같은 표시로 검사할 수 없는 규칙. 문제가 없으면 null. existing: 수정할 때 지금 종목 (등록이면 null)
    private async Task<(string Field, string Message)?> ValidateAsync(SaveStockRequest request, Stock? existing, CancellationToken cancellationToken)
    {
        // 다른 사람의 계좌 Id는 Global Query Filter 때문에 못 찾는다 → "없는 계좌"와 같은 문구 (있는지조차 알려주지 않는다)
        var accountId = request.AccountId!.Value;
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null) return (nameof(request.AccountId), "증권 계좌를 선택하세요.");
        if (account.Type != AccountType.Brokerage) return (nameof(request.AccountId), "증권 계좌만 선택할 수 있습니다.");
        // 사용하지 않는 계좌에는 새로 넣지 않는다 (TransactionService와 같은 규칙). 이미 그 계좌에 있던 종목은 그대로 고칠 수 있다
        if (!account.IsActive && existing?.AccountId != accountId) return (nameof(request.AccountId), "사용하지 않는 계좌입니다.");

        // 거래가 생긴 뒤 계좌를 바꾸면 매수·매도 돈이 어느 계좌에서 오갔는지가 통째로 바뀐다 (다음 단계에서 예수금에 반영)
        if (existing is not null && existing.AccountId != accountId
            && await db.StockTrades.AnyAsync(t => t.StockId == existing.Id, cancellationToken))
            return (nameof(request.AccountId), "거래가 있는 종목은 계좌를 바꿀 수 없습니다.");

        var name = request.Name.Trim();
        if (name == "") return (nameof(request.Name), "종목 이름을 입력하세요.");
        // ?. : existing이 null이면 null, 아니면 Id. ?? 0: null이면 0 (Id는 1부터라 0은 "제외할 종목 없음")
        var exceptId = existing?.Id ?? 0;
        if (await db.Stocks.AnyAsync(s => s.AccountId == accountId && s.Name == name && s.Id != exceptId, cancellationToken))
            return (nameof(request.Name), DuplicateNameMessage);

        if (request.CurrentPrice is { } price)
        {
            // 상장폐지 등으로 0원일 수 있어서 0은 받는다
            if (price < 0) return (nameof(request.CurrentPrice), "현재가는 0 이상이어야 합니다.");
            if (price >= TransactionService.MaxAmount) return (nameof(request.CurrentPrice), "현재가가 너무 큽니다.");
            if (price != decimal.Round(price, 6)) return (nameof(request.CurrentPrice), "현재가는 소수 여섯째 자리까지 입력할 수 있습니다.");
        }

        var currency = EffectiveCurrency(request, existing);
        if (!SupportedCurrencies.Contains(currency)) return (nameof(request.Currency), "지원하지 않는 통화입니다.");
        // 통화를 바꾸면 적어 둔 단가·수수료가 통째로 다른 돈이 된다
        if (existing is not null && existing.Currency != currency
            && await db.StockTrades.AnyAsync(t => t.StockId == existing.Id, cancellationToken))
            return (nameof(request.Currency), "거래가 있는 종목은 통화를 바꿀 수 없습니다.");
        if (!IsKrw(currency) && request.CurrentExchangeRate is { } currentRate && ExchangeRateError(currentRate) is { } currentRateError)
            return (nameof(request.CurrentExchangeRate), currentRateError);

        // 원화 종목의 자동 시세는 종목코드가 공용 종목 목록에 있어야 쓸 수 있다 (외화 종목은 환율이라 언제든 켤 수 있다)
        var priceSource = request.PriceSource ?? existing?.PriceSource ?? PriceSource.Manual;
        if (priceSource == PriceSource.Auto && IsKrw(currency))
        {
            var symbol = string.IsNullOrWhiteSpace(request.Symbol) ? null : NormalizeCode(request.Symbol);
            if (symbol is null || !await marketData.SecurityExistsAsync(symbol, cancellationToken))
                return (nameof(request.PriceSource), "자동 시세는 종목 검색으로 고른 국내 종목(종목코드)만 쓸 수 있습니다.");
        }

        if (RateError(request.FeeRate, "수수료율") is { } feeError) return (nameof(request.FeeRate), feeError);
        if (RateError(request.SellTaxRate, "매도 세금률") is { } taxError) return (nameof(request.SellTaxRate), taxError);
        return null;
    }

    // 비율(%)은 0~10, 소수 넷째 자리까지 (DB numeric(6,4)). 10%를 넘는 수수료·세금은 입력 실수로 본다
    // 통화 이름 정리: 비우면 KRW, 소문자도 받는다 (" usd " → "USD")
    private static string NormalizeCurrency(string? currency) =>
        string.IsNullOrWhiteSpace(currency) ? Krw : currency.Trim().ToUpperInvariant();

    private static bool IsKrw(string? currency) => NormalizeCurrency(currency) == Krw;

    // 통화의 최소 단위 자리수: 원·엔은 1 단위(0), 달러·유로·위안·홍콩달러는 센트(2). 외화 기준 추정 수수료·세금을 이 자리에서 버린다
    private static int CurrencyDecimals(string currency) => currency is Krw or "JPY" ? 0 : 2;

    // 요청의 통화. 비워 보냈으면 지금 종목의 통화(등록이면 KRW)
    private static string EffectiveCurrency(SaveStockRequest request, Stock? existing) =>
        request.Currency is null ? existing?.Currency ?? Krw : NormalizeCurrency(request.Currency);

    // 환율(1 외화 = ? 원): 0보다 크고 10만 원 미만, 소수 넷째 자리까지 (DB numeric(18,4))
    private static string? ExchangeRateError(decimal rate) => rate switch
    {
        <= 0 => "환율은 0보다 커야 합니다.",
        >= 100_000 => "환율이 너무 큽니다.",
        _ when rate != decimal.Round(rate, 4) => "환율은 소수 넷째 자리까지 입력할 수 있습니다.",
        _ => null,
    };

    private static string? RateError(decimal? rate, string label) => rate switch
    {
        null => null,
        < 0 or > 10 => $"{label}은 0~10% 사이로 입력하세요.",
        _ when rate != decimal.Round(rate.Value, 4) => $"{label}은 소수 넷째 자리까지 입력할 수 있습니다.",
        _ => null,
    };
}
