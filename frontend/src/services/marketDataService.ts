import { apiRequest } from '@/services/api'
import type { ExchangeRate, MarketDataStatus, Security } from '@/types/marketData'

// 공용 시세 API (결정 D37). 읽기만 한다. 값은 서버가 하루 한 번 갱신하므로 화면에서 자주 다시 부를 필요가 없다.

// query key. 검색어·날짜를 key에 넣으면 값마다 따로 캐시된다 → 같은 검색어를 다시 치면 요청 없이 바로 보인다
export const securitiesQueryKey = (query: string) => ['securities', query] as const
export const exchangeRatesQueryKey = (date?: string) => ['exchangeRates', 'latest', date ?? 'today'] as const
export const marketDataStatusQueryKey = ['marketDataStatus'] as const

// 이름 일부나 종목코드 앞자리로 국내 종목 검색 (최대 20개). 2글자 미만이면 Backend가 빈 목록을 준다
// encodeURIComponent: 한글·공백·&를 주소에 넣을 수 있는 모양(%EC%82%BC...)으로 바꾼다. 안 하면 "a&b"가 다른 파라미터로 잘린다
export async function searchSecurities(query: string): Promise<Security[]> {
  return apiRequest<Security[]>(`/api/securities?q=${encodeURIComponent(query)}`)
}

// 통화마다 가장 최근 환율. date('YYYY-MM-DD')를 주면 그날(없으면 그 전 가장 최근) 환율
export async function getLatestExchangeRates(date?: string): Promise<ExchangeRate[]> {
  return apiRequest<ExchangeRate[]>(date ? `/api/exchange-rates/latest?date=${date}` : '/api/exchange-rates/latest')
}

export async function getMarketDataStatus(): Promise<MarketDataStatus> {
  return apiRequest<MarketDataStatus>('/api/market-data/status')
}
