import { apiRequest } from '@/services/api'
import type { Stock, StockDetail, StockInput, StockSummary, StockTrade, StockTradeInput } from '@/types/stock'

// 주식 API (결정 D31). 평균매수가·손익 계산과 "가진 것보다 많이 팔기" 검사는 모두 Backend가 한다.

// query key 이름표. 종목·거래를 바꾼 뒤 ['stocks']를 invalidate하면 그 아래(목록·합계·상세)가 모두 다시 불러온다.
// (앞부분이 같은 key를 모두 찾아 무효화한다 — savingsQueryKey 설명 참고)
export const stocksQueryKey = ['stocks'] as const
export const stockSummaryQueryKey = [...stocksQueryKey, 'summary'] as const
export const stockDetailQueryKey = (id: number) => [...stocksQueryKey, 'detail', id] as const

// 내 종목 목록 + 종목별 계산 결과
export async function getStocks(): Promise<Stock[]> {
  return apiRequest<Stock[]>('/api/stocks')
}

export async function getStockSummary(): Promise<StockSummary> {
  return apiRequest<StockSummary>('/api/stocks/summary')
}

// 상세: 종목 + 거래내역. 내 종목이 아니거나 없으면 404 → ApiError
export async function getStockDetail(id: number): Promise<StockDetail> {
  return apiRequest<StockDetail>(`/api/stocks/${id}`)
}

export async function addStock(input: StockInput): Promise<Stock> {
  return apiRequest<Stock>('/api/stocks', { method: 'POST', body: input })
}

export async function updateStock(id: number, input: StockInput): Promise<Stock> {
  return apiRequest<Stock>(`/api/stocks/${id}`, { method: 'PUT', body: input })
}

// 종목을 지우면 거래내역과 배당 가계부 수입도 함께 지워진다 (Backend)
export async function deleteStock(id: number): Promise<void> {
  return apiRequest<void>(`/api/stocks/${id}`, { method: 'DELETE' })
}

export async function addStockTrade(stockId: number, input: StockTradeInput): Promise<StockTrade> {
  return apiRequest<StockTrade>(`/api/stocks/${stockId}/trades`, { method: 'POST', body: input })
}

export async function updateStockTrade(stockId: number, tradeId: number, input: StockTradeInput): Promise<StockTrade> {
  return apiRequest<StockTrade>(`/api/stocks/${stockId}/trades/${tradeId}`, { method: 'PUT', body: input })
}

// 지우면 뒤의 매도가 보유수량을 넘게 되는 매수는 409 → ApiError(message에 이유)
export async function deleteStockTrade(stockId: number, tradeId: number): Promise<void> {
  return apiRequest<void>(`/api/stocks/${stockId}/trades/${tradeId}`, { method: 'DELETE' })
}
