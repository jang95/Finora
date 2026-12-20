using System.ComponentModel.DataAnnotations;
using Finora.Api.Data.Entities;

namespace Finora.Api.DTOs;

// 종목 등록·수정 요청 (POST/PUT /api/stocks, 결정 D31). UserId는 받지 않는다 (인증 정보에서 정한다)
// - AccountId: 이 종목을 담을 증권 계좌. 내 계좌이고 종류가 증권이어야 한다 (StockService가 확인)
// - CurrentPrice: 직접 입력한 현재가. 비우면 평가손익을 계산하지 않는다
// - FeeRate / SellTaxRate: 추정 매도 비용 비율(%). 비우면 등록은 기본값, 수정은 지금 값 그대로
// - Currency: 거래 통화 (KRW, USD ...). 비우면 KRW. 거래가 생긴 뒤에는 바꿀 수 없다
// - CurrentExchangeRate: 외화 종목의 지금 환율 (1 외화 = ? 원). 원화 종목은 쓰지 않는다
// - PriceSource: Manual(직접 입력) / Auto(공용 시세, 결정 D37). 비우면 등록은 Manual, 수정은 지금 값 유지.
//   Auto면 원화 종목은 CurrentPrice를, 외화 종목은 CurrentExchangeRate를 무시하고 저장된 값을 그대로 둔다 (자동 값이 대신 쓰인다).
//   원화 종목의 Auto는 Symbol이 공용 종목 목록(GET /api/securities)에 있어야 한다
// int?·decimal?에 ?를 붙인 이유는 SaveAccountRequest 설명 참고
public record SaveStockRequest(
    [Required(ErrorMessage = "증권 계좌를 선택하세요.")]
    int? AccountId,
    [Required(ErrorMessage = "종목 이름을 입력하세요.")]
    [MaxLength(50, ErrorMessage = "종목 이름은 50자까지 입력할 수 있습니다.")]
    string Name,
    [MaxLength(20, ErrorMessage = "종목코드는 20자까지 입력할 수 있습니다.")]
    string? Symbol,
    decimal? CurrentPrice,
    decimal? FeeRate,
    decimal? SellTaxRate,
    // 앞뒤 공백(" usd ")은 StockService가 정리한 뒤 허용 목록으로 검사한다. 여기서는 터무니없이 긴 값만 막는다
    [MaxLength(10, ErrorMessage = "통화가 올바르지 않습니다.")]
    string? Currency = null,
    decimal? CurrentExchangeRate = null,
    [EnumDataType(typeof(PriceSource), ErrorMessage = "가격 출처가 올바르지 않습니다.")]
    PriceSource? PriceSource = null);

// 종목 + 계산 결과 (StockCalculator, 결정 D31). 금액은 모두 Backend가 계산한 값이다
// 현재가가 없으면(외화 종목은 현재 환율까지 없으면) MarketValue·UnrealizedProfit·ReturnRate는 null
// 단위: CurrentPrice·AveragePrice는 종목 통화(Currency). 그 밖의 금액(매입금액·손익·배당·평가금액)과 수익률은 모두 원화 기준
// 외화 종목만 (원화 종목은 null):
// - AverageExchangeRate: 매입환율 = 원화 매입금액 ÷ 외화 매입금액 (보유분을 평균 몇 원에 샀는지)
// - NativeUnrealizedProfit / NativeReturnRate: 외화 기준 평가손익·수익률 (환율 변화를 뺀 주가만의 손익)
// 자동 시세 (결정 D37):
// - PriceSource: 저장된 설정 (Manual / Auto)
// - PriceDate: 원화 종목의 CurrentPrice가 공용 시세(전일 종가)일 때 그 기준일. 직접 입력이면 null
//   (이때 PriceUpdatedAt은 서버가 시세를 받아 저장한 시각)
// - ExchangeRateDate: 외화 종목의 CurrentExchangeRate가 공용 환율일 때 그 고시일. 직접 입력이면 null
// Auto인데 공용 값이 아직 없으면(키 없음 등) 직접 입력해 둔 값을 쓰고 PriceDate·ExchangeRateDate는 null이다
public record StockResponse(
    int Id,
    int AccountId,
    string AccountName,
    string Name,
    string? Symbol,
    decimal? CurrentPrice,
    DateTime? PriceUpdatedAt,
    decimal FeeRate,
    decimal SellTaxRate,
    decimal Quantity,
    decimal AveragePrice,
    decimal CostBasis,
    decimal RealizedProfit,
    decimal DividendIncome,
    decimal? MarketValue,
    decimal? UnrealizedProfit,
    decimal? ReturnRate,
    string Currency = "KRW",
    decimal? CurrentExchangeRate = null,
    decimal? AverageExchangeRate = null,
    decimal? NativeUnrealizedProfit = null,
    decimal? NativeReturnRate = null,
    PriceSource PriceSource = PriceSource.Manual,
    DateOnly? PriceDate = null,
    DateOnly? ExchangeRateDate = null);

// 매수/매도/배당 등록·수정 요청 (POST/PUT /api/stocks/{id}/trades, 결정 D31)
// - 매수·매도: Quantity(수량), Price(주당 단가) 필수. Amount는 쓰지 않는다
// - 배당: Amount(세전 배당금 총액) 필수. Quantity·Price는 쓰지 않는다
// - Fee(수수료)·Tax(매도는 증권거래세, 배당은 배당소득세): 비우면 0
// - RecordAsIncome, CategoryId: 배당일 때만 쓴다 (SaveSavingEntryRequest의 이자와 같은 방식)
//   RecordAsIncome — 가계부 수입(세후)으로도 기록할지 (비우면 켬)
//   CategoryId — 그 수입의 카테고리. 비우면 내 "배당" 수입 카테고리 (수정할 때는 지금 카테고리 유지)
// - 수량 외의 금액(단가·배당금·수수료·세금)은 종목 통화로 적는다
// - ExchangeRate: 외화 종목은 필수 (그 거래의 환율, 1 외화 = ? 원). 원화 종목은 쓰지 않는다
public record SaveStockTradeRequest(
    [Required(ErrorMessage = "날짜를 입력하세요.")]
    DateOnly? Date,
    [Required(ErrorMessage = "거래 종류를 선택하세요.")]
    [EnumDataType(typeof(StockTradeType), ErrorMessage = "거래 종류가 올바르지 않습니다.")]
    StockTradeType? Type,
    decimal? Quantity,
    decimal? Price,
    decimal? Amount,
    decimal? Fee,
    decimal? Tax,
    [MaxLength(100, ErrorMessage = "메모는 100자 이하로 입력하세요.")]
    string? Memo,
    bool? RecordAsIncome = null,
    int? CategoryId = null,
    decimal? ExchangeRate = null);

// 거래 한 건. NetAmount: 이 거래로 증권 계좌 현금(예수금)이 바뀐 원화 금액 (Backend 계산)
//   매수 −(수량 × 단가 + 수수료) / 매도 +(수량 × 단가 − 수수료 − 세금) / 배당 +(배당금 − 세금 − 수수료)
//   외화 종목은 이 외화 금액 × 거래 환율(ExchangeRate)
public record StockTradeResponse(
    int Id,
    DateOnly Date,
    StockTradeType Type,
    decimal Quantity,
    decimal Price,
    decimal Amount,
    decimal Fee,
    decimal Tax,
    string? Memo,
    decimal NetAmount,
    int? TransactionId,
    int? CategoryId,
    string? CategoryName,
    decimal? ExchangeRate = null);

// GET /api/stocks/{id} — 종목 + 계산 결과 + 거래내역 (최근 거래 먼저)
public record StockDetailResponse(StockResponse Stock, List<StockTradeResponse> Trades);

// GET /api/stocks/summary — 투자 화면 대표 카드 (결정 D31). 모두 Backend가 decimal로 더한 값이다 (결정 D4)
// - MarketValue: 보유 종목 평가금액 합계. 현재가를 모르는 종목은 매입금액으로 센다 (UnpricedCount개)
// - CostBasis: 보유 종목 매입금액 합계 (수수료 제외)
// - UnrealizedProfit / ReturnRate: 현재가를 아는 보유 종목만의 평가손익 합계와 수익률(%). 그런 종목이 없으면 수익률 null
// - RealizedProfit / DividendIncome: 모든 종목(다 판 종목 포함)의 실현손익·배당(세후) 합계
public record StockSummaryResponse(
    decimal MarketValue,
    decimal CostBasis,
    decimal UnrealizedProfit,
    decimal? ReturnRate,
    decimal RealizedProfit,
    decimal DividendIncome,
    int UnpricedCount);
