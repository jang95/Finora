using Finora.Api.Auth;
using Finora.Api.Data.Entities;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Finora.Api.Data;

// DbContext = C# 코드와 DB 사이의 연결 창구. 여기서 테이블 목록과 세부 규칙을 정한다.
// 생성자의 options(접속 문자열 등)는 Program.cs에서 등록한 값이 자동으로 들어온다. (의존성 주입)
// IdentityDbContext<FinoraUser>를 상속하면 Identity 테이블(AspNetUsers, AspNetRoles 등)이 함께 만들어진다.
// 계획서 8장의 Users 테이블 = AspNetUsers
// currentUser: 지금 요청한 사용자. 사용자 소유 테이블의 조회 범위를 정하는 데 쓴다. (아래 Global Query Filter)
public class FinoraDbContext(DbContextOptions<FinoraDbContext> options, CurrentUser currentUser)
    : IdentityDbContext<FinoraUser>(options)
{
    // DbSet<T> = 테이블 하나. db.InviteCodes.Where(...) 처럼 조회한다.
    public DbSet<InviteCode> InviteCodes => Set<InviteCode>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<FixedExpense> FixedExpenses => Set<FixedExpense>();
    public DbSet<Saving> Savings => Set<Saving>();
    public DbSet<SavingEntry> SavingEntries => Set<SavingEntry>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Stock> Stocks => Set<Stock>();
    public DbSet<StockTrade> StockTrades => Set<StockTrade>();
    public DbSet<DashboardLayout> DashboardLayouts => Set<DashboardLayout>();
    public DbSet<AiMonthlyReport> AiMonthlyReports => Set<AiMonthlyReport>();
    // 공용 시세 테이블 (결정 D37). 사용자 소유가 아니라 Global Query Filter가 없다
    public DbSet<Security> Securities => Set<Security>();
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();

    // Global Query Filter에서 쓰는 현재 사용자 Id.
    // DbContext의 속성으로 두어야 EF Core가 쿼리를 실행할 때마다 그 시점의 값을 읽는다. (모델은 한 번만 만들어지고 재사용되므로)
    private string? CurrentUserId => currentUser.Id;

    // 클래스 모양만으로 정할 수 없는 규칙(길이 제한, 고유 인덱스 등)을 적는 곳.
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Identity 테이블 설정을 먼저 적용한다. 빠뜨리면 Identity 테이블 구성이 깨진다.
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<InviteCode>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(32);
            // 같은 초대코드가 두 번 생기지 않도록 고유(unique) 인덱스
            e.HasIndex(x => x.Code).IsUnique();
            // 외래 키: UsedByUserId는 AspNetUsers.Id를 가리킨다.
            // 사용자가 삭제되면 코드 기록은 남기고 UsedByUserId만 비운다(SetNull).
            e.HasOne<FinoraUser>()
                .WithMany()
                .HasForeignKey(x => x.UsedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Category>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(50);
            // enum을 숫자(0, 1)가 아니라 "Income"/"Expense" 문자열로 저장한다. DB를 직접 봐도 뜻을 알 수 있다.
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            // 한 사용자 안에서 같은 종류·같은 부모 아래에 같은 이름은 하나만 (다른 사용자와는 겹쳐도 된다, 결정 D23)
            // 대분류는 ParentId가 null이다. 보통 고유 인덱스는 null끼리를 "서로 다른 값"으로 봐서 대분류 이름이 겹쳐도 통과시킨다.
            // AreNullsDistinct(false) = PostgreSQL의 NULLS NOT DISTINCT: null끼리도 같은 값으로 보고 중복을 막는다.
            e.HasIndex(x => new { x.UserId, x.Type, x.ParentId, x.Name }).IsUnique().AreNullsDistinct(false);
            // 하위 분류가 있는 카테고리는 지울 수 없다. CategoryService도 먼저 확인하지만, DB가 최종으로 막는다.
            // NoAction인 이유는 아래 Transaction → Category와 같다 (사용자 삭제 Cascade 때 순서 문제).
            e.HasOne(x => x.Parent)
                .WithMany()
                .HasForeignKey(x => x.ParentId)
                .OnDelete(DeleteBehavior.NoAction);
            // 사용자가 삭제되면 그 사용자의 카테고리도 함께 삭제한다(Cascade).
            e.HasOne<FinoraUser>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            // Global Query Filter: 이 테이블을 조회할 때마다 "WHERE UserId = 현재 사용자" 조건이 자동으로 붙는다.
            // 코드에서 Where를 깜빡해도 다른 사람 데이터가 나오지 않는다. 로그인 전(null)이면 아무것도 조회되지 않는다.
            // 꼭 필요한 곳(테스트, 관리 작업)에서만 IgnoreQueryFilters()로 끌 수 있다.
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        modelBuilder.Entity<Transaction>(e =>
        {
            // numeric(18,2): 전체 18자리 중 소수 2자리. float/double은 쓰지 않는다 (결정 D4)
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Memo).HasMaxLength(100);
            // 월별 조회는 항상 "내 거래 중 이 기간"이라 (UserId, Date) 인덱스로 빨리 찾는다.
            e.HasIndex(x => new { x.UserId, x.Date });
            e.HasOne<FinoraUser>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            // 거래에서 쓰는 카테고리는 지울 수 없다. CategoryService도 먼저 확인하지만, DB가 최종으로 막는다.
            // Restrict가 아니라 NoAction인 이유: 사용자를 지우면 거래·카테고리가 함께 Cascade로 지워지는데,
            // Restrict는 행마다 즉시 검사해서 카테고리가 먼저 지워지는 순간 실패할 수 있다. NoAction은 문장이 끝날 때 검사한다.
            e.HasOne(x => x.Category)
                .WithMany()
                .HasForeignKey(x => x.CategoryId)
                .OnDelete(DeleteBehavior.NoAction);
            // 거래가 있는 계좌도 같은 이유로 지울 수 없다 (AccountService가 먼저 확인하고, DB가 최종으로 막는다)
            e.HasOne(x => x.Account)
                .WithMany()
                .HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.NoAction);
            // 이체의 받는 계좌도 같다 (결정 D34). 한 테이블이 같은 테이블(Accounts)을 두 번 가리키므로
            // 어느 탐색 속성이 어느 외래 키인지 HasOne(...).HasForeignKey(...)로 짝지어 적는다
            e.HasOne(x => x.ToAccount)
                .WithMany()
                .HasForeignKey(x => x.ToAccountId)
                .OnDelete(DeleteBehavior.NoAction);
            // 고정 지출을 지워도 이미 적힌 거래는 남기고 연결만 끊는다 (SetNull, 결정 D40)
            e.HasOne(x => x.FixedExpense)
                .WithMany()
                .HasForeignKey(x => x.FixedExpenseId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        // 고정 지출 (결정 D40)
        modelBuilder.Entity<FixedExpense>(e =>
        {
            // IsRowVersion: 저장할 때 버전을 비교한다 (FixedExpense.Version 설명 참고)
            e.Property(x => x.Version).IsRowVersion();
            e.Property(x => x.Name).HasMaxLength(50);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.HasIndex(x => x.UserId);
            e.HasOne<FinoraUser>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            // 고정 지출에서 쓰는 카테고리·계좌는 지울 수 없다 (NoAction 이유는 Transaction → Category 설명 참고)
            e.HasOne(x => x.Category)
                .WithMany()
                .HasForeignKey(x => x.CategoryId)
                .OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.Account)
                .WithMany()
                .HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.NoAction);

            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        // 저금 (결정 D24). 금액은 numeric(18,2), 비율(%)은 소수 셋째·둘째 자리까지
        modelBuilder.Entity<Saving>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(50);
            e.Property(x => x.BankName).HasMaxLength(50);
            e.Property(x => x.Memo).HasMaxLength(100);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.InterestMethod).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.PaymentType).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.TaxType).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.TargetAmount).HasPrecision(18, 2);
            e.Property(x => x.PlannedAmount).HasPrecision(18, 2);
            // numeric(6,3): 연이율 3.555%처럼 소수 셋째 자리까지 (최대 999.999)
            e.Property(x => x.InterestRate).HasPrecision(6, 3);
            // numeric(5,2): 세율 15.40%
            e.Property(x => x.TaxRate).HasPrecision(5, 2);
            e.HasIndex(x => x.UserId);
            e.HasOne<FinoraUser>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        modelBuilder.Entity<SavingEntry>(e =>
        {
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Memo).HasMaxLength(100);
            // 기간별 저금 합계("이번 달 저금")는 "내 기록 중 이 기간"이라 거래와 같은 (UserId, Date) 인덱스
            e.HasIndex(x => new { x.UserId, x.Date });
            // 기존 금액(Opening)은 저금 하나에 1건만. HasFilter: 조건에 맞는 행만 들어가는 부분(partial) 인덱스.
            // 입금·출금은 여러 건이어도 되고, Opening끼리만 SavingId가 겹치지 않게 DB가 막는다.
            e.HasIndex(x => x.SavingId)
                .IsUnique()
                .HasFilter("\"Type\" = 'Opening'")
                .HasDatabaseName("IX_SavingEntries_SavingId_Opening");
            // 가계부 거래 하나는 이자 기록 하나에만 연결된다
            e.HasIndex(x => x.TransactionId).IsUnique();
            e.HasOne<FinoraUser>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            // 저금을 지우면 그 기록도 함께 지운다
            e.HasOne(x => x.Saving)
                .WithMany()
                .HasForeignKey(x => x.SavingId)
                .OnDelete(DeleteBehavior.Cascade);
            // 연결된 가계부 거래가 지워지면 기록은 남기고 연결만 끊는다(SetNull). 같이 지우는 규칙은 서비스에서 처리한다
            e.HasOne(x => x.Transaction)
                .WithMany()
                .HasForeignKey(x => x.TransactionId)
                .OnDelete(DeleteBehavior.SetNull);
            // 입금·출금에 연결한 계좌 (결정 D35). 거래의 계좌와 같이 NoAction: 기록이 연결된 계좌는 지우지 못한다
            e.HasOne(x => x.Account)
                .WithMany()
                .HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.NoAction);

            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        // 계좌 (결정 D30)
        modelBuilder.Entity<Account>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(50);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.OpeningBalance).HasPrecision(18, 2);
            // 한 사용자 안에서 계좌 이름은 하나만. UserId로 시작하는 인덱스라 "내 계좌 목록" 조회에도 쓰인다
            e.HasIndex(x => new { x.UserId, x.Name }).IsUnique();
            e.HasOne<FinoraUser>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        // 주식 종목 (결정 D31)
        modelBuilder.Entity<Stock>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(50);
            e.Property(x => x.Symbol).HasMaxLength(20);
            // 주식 단가는 numeric(18,6) (계획서 8장 공통 규칙). 해외 주식은 소수 넷째 자리 가격도 있다
            e.Property(x => x.CurrentPrice).HasPrecision(18, 6);
            // HasDefaultValue: 이미 있는 종목(원화)에도 값이 들어가게 Migration이 기본값 KRW로 칸을 만든다
            e.Property(x => x.Currency).HasMaxLength(3).HasDefaultValue("KRW");
            e.Property(x => x.CurrentExchangeRate).HasPrecision(18, 4);
            // numeric(6,4): 0.0150%처럼 소수 넷째 자리까지 (최대 99.9999)
            e.Property(x => x.FeeRate).HasPrecision(6, 4);
            e.Property(x => x.SellTaxRate).HasPrecision(6, 4);
            // 기존 종목도 Migration이 "Manual"로 채운다 (Currency의 HasDefaultValue와 같은 이유)
            e.Property(x => x.PriceSource).HasConversion<string>().HasMaxLength(16).HasDefaultValue(PriceSource.Manual);
            // 같은 증권 계좌 안에서 종목 이름은 하나만 (다른 계좌에는 같은 종목이 또 있을 수 있다)
            e.HasIndex(x => new { x.UserId, x.AccountId, x.Name }).IsUnique();
            e.HasOne<FinoraUser>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            // 종목이 있는 계좌는 지울 수 없다 (AccountService가 먼저 확인하고 DB가 최종으로 막는다. NoAction 이유는 Transaction → Category 설명 참고)
            e.HasOne(x => x.Account)
                .WithMany()
                .HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.NoAction);

            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        // 주식 거래: 매수 / 매도 / 배당 (결정 D31)
        modelBuilder.Entity<StockTrade>(e =>
        {
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Quantity).HasPrecision(18, 6);
            e.Property(x => x.Price).HasPrecision(18, 6);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Fee).HasPrecision(18, 2);
            e.Property(x => x.Tax).HasPrecision(18, 2);
            e.Property(x => x.ExchangeRate).HasPrecision(18, 4);
            e.Property(x => x.Memo).HasMaxLength(100);
            // 종목 하나의 거래를 모아 계산하므로 StockId로 찾는다. 기간 조회(통계)용으로 (UserId, Date)도 둔다
            e.HasIndex(x => x.StockId);
            e.HasIndex(x => new { x.UserId, x.Date });
            e.HasOne<FinoraUser>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            // 종목을 지우면 그 거래내역도 함께 지운다 (저금 → 저금 기록과 같음. 화면에서 한 번 더 묻는다)
            e.HasOne(x => x.Stock)
                .WithMany()
                .HasForeignKey(x => x.StockId)
                .OnDelete(DeleteBehavior.Cascade);
            // 배당 수입 거래 하나는 배당 기록 하나에만 연결된다. 가계부에서 그 거래를 지우면 기록은 남기고 연결만 끊는다
            // (SavingEntries의 이자 연결과 같은 규칙)
            e.HasIndex(x => x.TransactionId).IsUnique();
            e.HasOne(x => x.Transaction)
                .WithMany()
                .HasForeignKey(x => x.TransactionId)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        // 공용 종목·전일 종가 (결정 D37). UserId·HasQueryFilter가 없다: 모든 사용자가 같은 행을 읽는다.
        // 사용자 API는 읽기만 하고, 쓰기는 서버의 자동 갱신(MarketDataRefresher)만 한다
        modelBuilder.Entity<Security>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(6);
            e.Property(x => x.Isin).HasMaxLength(12);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Market).HasMaxLength(16);
            e.Property(x => x.ClosePrice).HasPrecision(18, 2);
            // 갱신할 때 종목코드로 찾아 고친다(upsert) → 같은 코드는 한 줄만
            e.HasIndex(x => x.Code).IsUnique();
        });

        // 공용 날짜별 환율 (결정 D37). 통화·날짜마다 한 줄
        modelBuilder.Entity<ExchangeRate>(e =>
        {
            e.Property(x => x.Currency).HasMaxLength(3);
            // numeric(18,6): 엔화(100엔 고시)를 1엔으로 나눈 값도 잘리지 않게 소수 여섯째 자리까지
            e.Property(x => x.Rate).HasPrecision(18, 6);
            e.HasIndex(x => new { x.Currency, x.RateDate }).IsUnique();
        });

        // 위젯 배치 (결정 D27)
        modelBuilder.Entity<DashboardLayout>(e =>
        {
            e.Property(x => x.Page).HasMaxLength(32);
            // jsonb: PostgreSQL의 JSON 컬럼. 문자열로 저장하지만 JSON 형식이 아니면 DB가 거부하고, 필요하면 안을 조건으로 조회할 수도 있다
            e.Property(x => x.LayoutJson).HasColumnType("jsonb");
            // 사용자·화면당 배치는 하나만
            e.HasIndex(x => new { x.UserId, x.Page }).IsUnique();
            e.HasOne<FinoraUser>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        // AI 월간 분석 (결정 D38)
        modelBuilder.Entity<AiMonthlyReport>(e =>
        {
            e.Property(x => x.ResultJson).HasColumnType("jsonb");
            e.Property(x => x.Model).HasMaxLength(64);
            // 진행 상태를 글자로 저장 (결정 D39, AiMonthlyReport.Status 설명 참고)
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.ErrorCode).HasMaxLength(32);
            e.Property(x => x.ErrorMessage).HasMaxLength(200);
            // 사용자·연·월당 하나만 ("다시 분석"은 덮어쓴다)
            e.HasIndex(x => new { x.UserId, x.Year, x.Month }).IsUnique();
            e.HasOne<FinoraUser>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });
    }
}
