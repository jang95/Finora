using System.ComponentModel.DataAnnotations;
using Finora.Api.Data.Entities;

namespace Finora.Api.DTOs;

// 계좌 등록·수정 요청 (POST/PUT /api/accounts). UserId는 받지 않는다 (인증 정보에서 정한다)
// 값 타입(enum, decimal, DateOnly)에 ?를 붙인 이유: 안 보냈을 때 0이나 첫 번째 값으로 채워지지 않고 [Required]에 걸리게 한다
// IsActive: 비우면 등록은 사용 중(true), 수정은 지금 값 그대로
public record SaveAccountRequest(
    [Required(ErrorMessage = "계좌 이름을 입력하세요.")]
    [MaxLength(50, ErrorMessage = "계좌 이름은 50자까지 입력할 수 있습니다.")]
    string Name,
    [Required(ErrorMessage = "계좌 종류를 선택하세요.")]
    [EnumDataType(typeof(AccountType), ErrorMessage = "계좌 종류가 올바르지 않습니다.")]
    AccountType? Type,
    [Required(ErrorMessage = "기준 금액을 입력하세요.")]
    decimal? OpeningBalance,
    [Required(ErrorMessage = "기준일을 입력하세요.")]
    DateOnly? OpeningDate,
    bool? IsActive);

// Balance: 현재 잔액 (Backend가 계산한 값, 결정 D30)
public record AccountResponse(
    int Id,
    string Name,
    AccountType Type,
    decimal OpeningBalance,
    DateOnly OpeningDate,
    bool IsActive,
    decimal Balance);

// 자산 화면의 합계 (GET /api/accounts/summary, 결정 D30)
// - AccountTotal: 모든 계좌 잔액 합계. 사용 안 함 계좌에 남은 돈도 내 돈이라 포함한다
// - SavingTotal: 오늘까지의 모든 저금 금액 합계 (저금 화면의 "전체 저금"과 같은 값)
// - StockTotal: 보유 주식 평가금액 합계 (투자 화면 대표 카드와 같은 값. 현재가가 없는 종목은 매입금액, 결정 D31)
// - TotalAssets: 총자산 = 셋의 합. 주식을 산 돈은 예수금(계좌 합계)에서 빠지고 주식 평가금액으로 들어온다
public record AssetSummaryResponse(decimal AccountTotal, decimal SavingTotal, decimal StockTotal, decimal TotalAssets);
