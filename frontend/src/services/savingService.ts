import { apiRequest } from '@/services/api'
import type {
  CloseSavingInput,
  OpeningEstimate,
  OpeningEstimateInput,
  Saving,
  SavingDetail,
  SavingEntry,
  SavingEntryInput,
  SavingInput,
  SavingStatus,
  SavingsSummary,
} from '@/types/saving'

// 저금 API (결정 D24). 종류별 규칙 검사·금액 계산은 모두 Backend가 한다.

// query key 이름표. 저금을 바꾼 뒤 ['savings']를 invalidate하면 그 아래(목록·합계·상세)가 모두 다시 불러온다.
// (TanStack Query는 앞부분이 같은 key를 모두 찾아 무효화한다 — categoriesQueryKey 설명 참고)
export const savingsQueryKey = ['savings'] as const
export const savingDetailQueryKey = (id: number) => [...savingsQueryKey, 'detail', id] as const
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

// 상세: 저금 + 기록 목록. 내 저금이 아니거나 없으면 404 → ApiError
export async function getSavingDetail(id: number): Promise<SavingDetail> {
  return apiRequest<SavingDetail>(`/api/savings/${id}`)
}

// 기록 추가. 종류별 규칙(적금·예금은 출금 불가, 예금 원금은 1번, 진행 중인 저금만)은 Backend가 확인한다
export async function addSavingEntry(savingId: number, input: SavingEntryInput): Promise<SavingEntry> {
  return apiRequest<SavingEntry>(`/api/savings/${savingId}/entries`, { method: 'POST', body: input })
}

// 기록 수정 (종류는 바꿀 수 없다). 이자 기록이면 연결된 가계부 수입도 Backend가 함께 고친다
export async function updateSavingEntry(savingId: number, entryId: number, input: SavingEntryInput): Promise<SavingEntry> {
  return apiRequest<SavingEntry>(`/api/savings/${savingId}/entries/${entryId}`, { method: 'PUT', body: input })
}

// 기록 삭제. 이자 기록이면 연결된 가계부 수입도 함께 지워진다
export async function deleteSavingEntry(savingId: number, entryId: number): Promise<void> {
  await apiRequest<void>(`/api/savings/${savingId}/entries/${entryId}`, { method: 'DELETE' })
}

// 수정. 종류는 바꿀 수 없다. openingAmount를 비우면 기존 금액 기록이 지워진다
export async function updateSaving(id: number, input: SavingInput): Promise<Saving> {
  return apiRequest<Saving>(`/api/savings/${id}`, { method: 'PUT', body: input })
}

// 삭제. 기록과, 이자로 연결된 가계부 수입도 함께 지워진다 (결정 D24)
export async function deleteSaving(id: number): Promise<void> {
  await apiRequest<void>(`/api/savings/${id}`, { method: 'DELETE' })
}

// 상태 변경 (진행 중 / 완료 / 보관). 적금·예금·청약은 남은 돈이 있으면 완료로 바꿀 수 없다 (만기 수령·해지로) → 409
export async function updateSavingStatus(id: number, status: SavingStatus): Promise<Saving> {
  return apiRequest<Saving>(`/api/savings/${id}/status`, { method: 'PUT', body: { status } })
}

// 만기 수령·중도해지. 이자 기록 → 남은 금액 전부 출금 → 완료를 Backend가 한 번에(트랜잭션 하나로) 처리한다
export async function closeSaving(id: number, input: CloseSavingInput): Promise<SavingDetail> {
  return apiRequest<SavingDetail>(`/api/savings/${id}/close`, { method: 'POST', body: input })
}

// 이미 가입한 적금의 기존 금액 추정 (정액: 회차 × 월 납입액, 26주형: 1~n주차 합).
// 화면에서 직접 곱하지 않고 Backend에 계산을 맡긴다 (금액 계산은 Backend decimal, 결정 D4). 저장은 하지 않는다
// [URLSearchParams] 객체 → "a=1&b=2" 쿼리 문자열. 값을 알맞게 인코딩해 주고, 선택 값(count)을 넣고 뺄 때 편하다
export async function estimateOpening(input: OpeningEstimateInput): Promise<OpeningEstimate> {
  const params = new URLSearchParams({
    paymentType: input.paymentType,
    plannedAmount: String(input.plannedAmount),
    startDate: input.startDate,
    maturityDate: input.maturityDate,
  })
  if (input.count !== undefined) params.set('count', String(input.count))
  return apiRequest<OpeningEstimate>(`/api/savings/opening-estimate?${params}`)
}
