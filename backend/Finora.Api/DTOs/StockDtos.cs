using System.ComponentModel.DataAnnotations;

namespace Finora.Api.DTOs;

// 종목 등록·수정 요청 (POST/PUT /api/stocks, 결정 D31). UserId는 받지 않는다 (인증 정보에서 정한다)
// - AccountId: 이 종목을 담을 증권 계좌. 내 계좌이고 종류가 증권이어야 한다 (StockService가 확인)
// - CurrentPrice: 직접 입력한 현재가. 비우면 평가손익을 계산하지 않는다
// - FeeRate / SellTaxRate: 추정 매도 비용 비율(%). 비우면 등록은 기본값(0.015 / 0.20), 수정은 지금 값 그대로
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
    decimal? SellTaxRate);

// 종목 + 계산 결과 (StockCalculator, 결정 D31). 금액은 모두 Backend가 계산한 값이다
// 현재가가 없으면 MarketValue·UnrealizedProfit·ReturnRate는 null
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
    decimal? ReturnRate);
