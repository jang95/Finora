// 계좌(자산). Backend의 AccountDtos와 모양을 맞춘다 (결정 D30)
// 예금·적금은 여기에 없다. 저금(types/saving.ts)에서 관리한다 (같은 돈을 두 번 적지 않게)
// Brokerage(증권): 주식 종목을 담는 계좌. 잔액은 예수금 (결정 D31)
export type AccountType = 'Bank' | 'Cash' | 'Brokerage' | 'Other'

// 계좌 종류 → 화면 표시 이름.
// Record<키 타입, 값 타입>: 키가 정해진 객체 타입. AccountType을 모두 적지 않으면 에러가 나서 빠뜨릴 수 없다.
export const ACCOUNT_TYPE_LABELS: Record<AccountType, string> = {
  Bank: '은행',
  Cash: '현금',
  Brokerage: '증권',
  Other: '기타',
}

export interface Account {
  id: number
  name: string
  type: AccountType
  openingBalance: number // 기준 금액: 기준일이 시작될 때 있던 돈. 마이너스 통장이면 음수
  openingDate: string // 기준일 'YYYY-MM-DD'
  isActive: boolean // false면 더 이상 쓰지 않는 계좌
  balance: number // 현재 잔액 (Backend가 계산한 값)
}

// 등록·수정할 때 보내는 값.
// Omit<Account, ...>: Account에서 서버가 정하는 값(id, balance)만 뺀 타입
export type AccountInput = Omit<Account, 'id' | 'balance'>

// 자산 화면의 합계. Backend가 decimal로 계산해서 내려준다 (결정 D4)
export interface AssetSummary {
  accountTotal: number
  savingTotal: number
  stockTotal: number // 보유 주식 평가금액 (현재가가 없는 종목은 매입금액, 결정 D31)
  totalAssets: number // 계좌 합계 + 저금 합계 + 주식
}

// 자산 변화 그래프의 한 달 (GET /api/accounts/history, 결정 D36). Backend AssetHistoryResponse와 같은 모양
// 자산 화면 합계(AssetSummary)와 다른 점: 주식은 평가금액이 아니라 매입금액이다 (과거 시세가 없어서)
export interface AssetHistoryMonth {
  month: string // 'YYYY-MM'
  date: string // 기준일 'YYYY-MM-DD' (그달 말일. 조회 끝 날짜나 오늘이 더 이르면 그날)
  accountTotal: number
  savingTotal: number
  stockTotal: number // 그날 보유한 주식의 매입금액 (원화)
  totalAssets: number
}
