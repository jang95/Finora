// 고정 지출: 매달 결제일에 가계부 지출로 자동 기록되는 항목 (결정 D40). Backend의 FixedExpenseDtos와 같은 모양
export interface FixedExpense {
  id: number
  name: string
  amount: number
  paymentDay: number // 1~31. 그달에 없는 날이면 말일에 기록된다
  categoryId: number
  categoryName: string
  accountId?: number
  accountName?: string
  moveToBusinessDay: boolean // 결제일이 주말·공휴일이면 다음 영업일에 기록 (결정 D41)
  isActive: boolean // false면 일시정지
  nextDate?: string // 다음에 기록할 날짜 'YYYY-MM-DD' (휴일이라 미뤄졌으면 미룬 날짜). 일시정지 중이면 없다
}

export interface FixedExpenseList {
  monthlyTotal: number // 진행 중인 항목의 한 달 합계 (Backend decimal 계산, 결정 D4)
  items: FixedExpense[] // 진행 중 먼저, 다음 결제가 가까운 순서
}

// 대시보드 카드: 이번 달에 아직 기록하지 않은 결제 합계 + 가까운 결제 최대 3건
export interface UpcomingFixedExpenses {
  remainingTotal: number
  remainingCount: number
  upcoming: { fixedExpenseId: number; name: string; amount: number; date: string }[]
}

// 등록·수정할 때 보내는 값. 이름(categoryName 등)과 다음 결제 날짜는 Backend가 정한다 (Omit 설명은 types/transaction.ts)
// & { ... }: 두 타입을 합친다 (교차 타입). C#이라면 속성을 하나 더 가진 record를 새로 만드는 것과 비슷하다
export type FixedExpenseInput = Omit<FixedExpense, 'id' | 'categoryName' | 'accountName' | 'nextDate'> & {
  startMonth?: string // 시작하는 달의 1일 'YYYY-MM-01'. 등록할 때만 보낸다 (결정 D42)
}
