import { useQuery } from '@tanstack/react-query'
import { exchangeRatesQueryKey, getLatestExchangeRates, searchSecurities, securitiesQueryKey } from '@/services/marketDataService'

// 자동으로 받을 수 있는 값 하나 (결정 D37): 원화 종목은 전일 종가, 외화 종목은 지금 환율
export interface AutoQuote {
  value: number
  date: string // 'YYYY-MM-DD' 기준일
}

// 6자리 종목코드 모양인지 (공용 종목 목록의 Code와 같은 모양: 숫자·영문 대문자)
const CODE_PATTERN = /^[0-9A-Z]{6}$/

// 이 종목이 자동 시세를 쓸 수 있으면 그 값을, 아니면 undefined를 돌려준다.
// - 원화 종목: 종목코드로 공용 종목 목록을 찾아 정확히 같은 코드가 있으면 그 종가
// - 외화 종목: 그 통화의 가장 최근 환율
// "자동 시세로 되돌리기"·"자동 시세 쓰기"를 보여줄지 정할 때 쓴다 (없는 종목을 Auto로 보내면 Backend가 400)
// hook은 조건문 안에서 부를 수 없어서(React 규칙: 매번 같은 순서로 불려야 한다) 두 useQuery를 항상 부르고 enabled로 끈다
export function useAutoQuote(currency: string, symbol: string | undefined): AutoQuote | undefined {
  const isKrw = currency === 'KRW'
  const code = symbol?.trim().toUpperCase() ?? ''
  const canLookUpCode = isKrw && CODE_PATTERN.test(code)

  const securityQuery = useQuery({
    // SecuritySearch와 같은 queryKey 모양이라, 검색 결과로 이미 받아 둔 값이 있으면 그대로 쓴다
    queryKey: securitiesQueryKey(code),
    queryFn: () => searchSecurities(code),
    enabled: canLookUpCode,
    staleTime: 5 * 60 * 1000,
  })
  const ratesQuery = useQuery({
    queryKey: exchangeRatesQueryKey(),
    queryFn: () => getLatestExchangeRates(),
    enabled: !isKrw,
    staleTime: 5 * 60 * 1000,
  })

  if (isKrw) {
    if (!canLookUpCode) return undefined
    const security = securityQuery.data?.find((s) => s.code === code)
    return security && { value: security.closePrice, date: security.priceDate }
  }
  const rate = ratesQuery.data?.find((r) => r.currency === currency)
  return rate && { value: rate.rate, date: rate.rateDate }
}
