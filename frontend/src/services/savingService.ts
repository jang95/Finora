import { apiRequest } from '@/services/api'
import type { Saving, SavingInput, SavingsSummary } from '@/types/saving'

// 저금 API (결정 D24). 종류별 규칙 검사·금액 계산은 모두 Backend가 한다.

// query key 이름표. 저금을 바꾼 뒤 ['savings']를 invalidate하면 그 아래(목록·합계·상세)가 모두 다시 불러온다.
// (TanStack Query는 앞부분이 같은 key를 모두 찾아 무효화한다 — categoriesQueryKey 설명 참고)
export const savingsQueryKey = ['savings'] as const
export const savingsSummaryQueryKey = (from: string, to: string) => [...savingsQueryKey, 'summary', from, to] as const

// 내 저금 목록 (진행 중 → 완료 → 보관 순, 같은 상태 안에서는 최근 등록이 위)
export async function getSavings(): Promise<Saving[]> {
  return apiRequest<Saving[]>('/api/savings')
}

// 기간별 저금 합계. from = to = 오늘이면 totalBalance가 "지금 모든 저금의 합계"가 된다
export async function getSavingsSummary(from: string, to: string): Promise<SavingsSummary> {
  return apiRequest<SavingsSummary>(`/api/savings/summary?from=${from}&to=${to}`)
}

// 등록. 종류별 필수 칸·날짜 순서 검사는 Backend가 하고, 틀리면 ApiError(message에 문구)를 던진다
export async function addSaving(input: SavingInput): Promise<Saving> {
  return apiRequest<Saving>('/api/savings', { method: 'POST', body: input })
}
