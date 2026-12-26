using Finora.Api.Data.Entities;

namespace Finora.Api.DTOs;

// 거래 한 건 응답. Frontend의 Transaction 타입(types/transaction.ts)과 같은 이름이다.
// AccountId·AccountName은 계좌를 고른 거래에만 있다. 값이 null인 속성은 JSON에서 빠진다 (Program.cs 설정)
// FixedExpenseId는 고정 지출이 자동으로 적은 거래에만 있다 (결정 D40)
// 이체(Transfer)는 AccountId가 보내는 계좌, ToAccountId·ToAccountName이 받는 계좌다 (결정 D34)
public record TransactionResponse(
    int Id,
    DateOnly Date,
    TransactionType Type,
    int? CategoryId,
    string? CategoryName,
    decimal Amount,
    string? Memo,
    int? AccountId,
    string? AccountName,
    int? ToAccountId = null,
    string? ToAccountName = null,
    int? FixedExpenseId = null);
