import { apiRequest } from '@/services/api'
import type { FixedExpense, FixedExpenseInput, FixedExpenseList, UpcomingFixedExpenses } from '@/types/fixedExpense'

// 고정 지출 API (결정 D40). 다음 결제 날짜와 합계는 Backend가 계산한다.

// TanStack Query 캐시 이름표 (transactionsQueryKey 설명 참고)
export const fixedExpensesQueryKey = ['fixed-expenses'] as const
// ['fixed-expenses']로 시작하므로, 고정 지출을 바꾸고 invalidate하면 대시보드 카드도 함께 낡은 것이 된다
export const upcomingFixedExpensesQueryKey = [...fixedExpensesQueryKey, 'upcoming'] as const

export async function getFixedExpenses(): Promise<FixedExpenseList> {
  return apiRequest<FixedExpenseList>('/api/fixed-expenses')
}

export async function getUpcomingFixedExpenses(): Promise<UpcomingFixedExpenses> {
  return apiRequest<UpcomingFixedExpenses>('/api/fixed-expenses/upcoming')
}

export async function addFixedExpense(input: FixedExpenseInput): Promise<FixedExpense> {
  return apiRequest<FixedExpense>('/api/fixed-expenses', { method: 'POST', body: input })
}

export async function updateFixedExpense(id: number, input: FixedExpenseInput): Promise<FixedExpense> {
  return apiRequest<FixedExpense>(`/api/fixed-expenses/${id}`, { method: 'PUT', body: input })
}

// 이미 가계부에 적힌 거래는 지워지지 않는다
export async function deleteFixedExpense(id: number): Promise<void> {
  await apiRequest<void>(`/api/fixed-expenses/${id}`, { method: 'DELETE' })
}
