import { apiRequest } from '@/services/api'
import type { Account, AccountInput, AssetHistoryMonth, AssetSummary } from '@/types/asset'

// 계좌(자산) API (결정 D30). 이름 중복·날짜 검사와 합계 계산은 모두 Backend가 한다.

// query key 이름표. 계좌를 바꾼 뒤 ['accounts']를 invalidate하면 목록과 합계를 모두 다시 불러온다 (savingsQueryKey 설명 참고)
export const accountsQueryKey = ['accounts'] as const
export const assetSummaryQueryKey = [...accountsQueryKey, 'summary'] as const
// 자산 변화 그래프(결정 D36). ['accounts']로 시작하므로 계좌·거래·저금 입출금·주식 거래를 바꾼 화면이
// ['accounts']를 invalidate하면 이 그래프도 함께 다시 불러온다 (따로 invalidate할 곳을 늘리지 않는다)
export const assetHistoryQueryKey = (from: string, to: string) => [...accountsQueryKey, 'history', from, to] as const

// 내 계좌 목록 (사용 중인 계좌가 먼저)
export async function getAccounts(): Promise<Account[]> {
  return apiRequest<Account[]>('/api/accounts')
}

// 오늘 기준 총자산: 계좌 합계 + 저금 합계 + 주식 평가금액
export async function getAssetSummary(): Promise<AssetSummary> {
  return apiRequest<AssetSummary>('/api/accounts/summary')
}

// 달마다 말일 기준 계좌·저금·주식 합계 (최대 24개월, 오늘 이후 달은 없다)
export async function getAssetHistory(from: string, to: string): Promise<AssetHistoryMonth[]> {
  return apiRequest<AssetHistoryMonth[]>(`/api/accounts/history?from=${from}&to=${to}`)
}

export async function addAccount(input: AccountInput): Promise<Account> {
  return apiRequest<Account>('/api/accounts', { method: 'POST', body: input })
}

export async function updateAccount(id: number, input: AccountInput): Promise<Account> {
  return apiRequest<Account>(`/api/accounts/${id}`, { method: 'PUT', body: input })
}

export async function deleteAccount(id: number): Promise<void> {
  await apiRequest<void>(`/api/accounts/${id}`, { method: 'DELETE' })
}
