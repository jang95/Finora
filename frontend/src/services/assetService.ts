import { apiRequest } from '@/services/api'
import type { Account, AccountInput, AssetSummary } from '@/types/asset'

// 계좌(자산) API (결정 D30). 이름 중복·날짜 검사와 합계 계산은 모두 Backend가 한다.

// query key 이름표. 계좌를 바꾼 뒤 ['accounts']를 invalidate하면 목록과 합계를 모두 다시 불러온다 (savingsQueryKey 설명 참고)
export const accountsQueryKey = ['accounts'] as const
export const assetSummaryQueryKey = [...accountsQueryKey, 'summary'] as const

// 내 계좌 목록 (사용 중인 계좌가 먼저)
export async function getAccounts(): Promise<Account[]> {
  return apiRequest<Account[]>('/api/accounts')
}

// 총자산: 계좌 합계 + 저금 합계
export async function getAssetSummary(): Promise<AssetSummary> {
  return apiRequest<AssetSummary>('/api/accounts/summary')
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
