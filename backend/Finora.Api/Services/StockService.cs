using Finora.Api.Auth;
using Finora.Api.Data;
using Finora.Api.Data.Entities;
using Finora.Api.DTOs;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Finora.Api.Services;

// 주식 종목 등록·수정·삭제와 계산 결과 조회 (결정 D31).
// db.Stocks·db.StockTrades·db.Accounts는 Global Query Filter로 항상 "현재 사용자 것"만 보인다 → 다른 사람의 Id는 404나 입력 오류가 된다.
public class StockService(FinoraDbContext db, CurrentUser currentUser)
{
    // 등록할 때 비율을 비우면 쓰는 기본값(%): 키움 잔고 화면의 수수료율, 2026년 매도 세금(증권거래세 + 농어촌특별세)
    public const decimal DefaultFeeRate = 0.015m;
    public const decimal DefaultSellTaxRate = 0.20m;

    private const string DuplicateNameMessage = "이 계좌에 같은 이름의 종목이 이미 있습니다.";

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

        return stocks.Select(s => ToResponse(s, trades[s.Id])).ToList();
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
            FeeRate = DefaultFeeRate,
            SellTaxRate = DefaultSellTaxRate,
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
        var stock = await db.Stocks.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (stock is null) return ServiceResult<StockResponse>.NotFound();
        if (await ValidateAsync(request, stock, cancellationToken) is { } error)
            return ServiceResult<StockResponse>.Invalid(error.Field, error.Message);

        Apply(stock, request, DateTime.UtcNow);
        if (!await TrySaveAsync(cancellationToken))
            return ServiceResult<StockResponse>.Invalid(nameof(request.Name), DuplicateNameMessage);
        return ServiceResult<StockResponse>.Ok(await GetResponseAsync(id, cancellationToken));
    }

    // 종목을 지우면 거래내역도 함께 지워진다 (DB Cascade, FinoraDbContext 설명 참고)
    public async Task<ServiceResult<bool>> DeleteAsync(int id, CancellationToken cancellationToken)
    {
        var stock = await db.Stocks.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (stock is null) return ServiceResult<bool>.NotFound();

        db.Stocks.Remove(stock);
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult<bool>.Ok(true);
    }

    // ---- 내부 도우미 ----

    // 종목 + 그 거래 → 응답. 보유수량·손익은 저장하지 않고 여기서 매번 계산한다 (결정 D31)
    private static StockResponse ToResponse(Stock stock, IEnumerable<StockTrade> trades)
    {
        var c = StockCalculator.Calculate(trades, stock.CurrentPrice, new StockCostRates(stock.FeeRate, stock.SellTaxRate));
        return new StockResponse(
            stock.Id, stock.AccountId, stock.Account.Name, stock.Name, stock.Symbol,
            stock.CurrentPrice, stock.PriceUpdatedAt, stock.FeeRate, stock.SellTaxRate,
            c.Quantity, c.AveragePrice, c.CostBasis, c.RealizedProfit, c.DividendIncome,
            c.MarketValue, c.UnrealizedProfit, c.ReturnRate);
    }

    private async Task<StockResponse> GetResponseAsync(int id, CancellationToken cancellationToken)
    {
        var stock = await db.Stocks.AsNoTracking().Include(s => s.Account).SingleAsync(s => s.Id == id, cancellationToken);
        var trades = await db.StockTrades.AsNoTracking().Where(t => t.StockId == id).ToListAsync(cancellationToken);
        return ToResponse(stock, trades);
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
        if (stock.CurrentPrice != request.CurrentPrice)
        {
            stock.CurrentPrice = request.CurrentPrice;
            stock.PriceUpdatedAt = request.CurrentPrice is null ? null : now;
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
            if (price > TransactionService.MaxAmount) return (nameof(request.CurrentPrice), "현재가가 너무 큽니다.");
            if (price != decimal.Round(price, 6)) return (nameof(request.CurrentPrice), "현재가는 소수 여섯째 자리까지 입력할 수 있습니다.");
        }

        if (RateError(request.FeeRate, "수수료율") is { } feeError) return (nameof(request.FeeRate), feeError);
        if (RateError(request.SellTaxRate, "매도 세금률") is { } taxError) return (nameof(request.SellTaxRate), taxError);
        return null;
    }

    // 비율(%)은 0~10, 소수 넷째 자리까지 (DB numeric(6,4)). 10%를 넘는 수수료·세금은 입력 실수로 본다
    private static string? RateError(decimal? rate, string label) => rate switch
    {
        null => null,
        < 0 or > 10 => $"{label}은 0~10% 사이로 입력하세요.",
        _ when rate != decimal.Round(rate.Value, 4) => $"{label}은 소수 넷째 자리까지 입력할 수 있습니다.",
        _ => null,
    };
}
