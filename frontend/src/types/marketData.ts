// 공용 시세 (결정 D37). Backend MarketDataDtos.cs와 이름·형태를 맞춘다.
// 모든 사용자가 같은 값을 받는다 (사용자 소유 데이터가 아님). 하루 한 번 서버가 공공 API에서 받아 저장한 값이다.

// 종목 검색 결과 한 줄 (GET /api/securities?q=)
export interface Security {
  code: string // 6자리 종목코드 (예: 005930)
  name: string
  market: 'KOSPI' | 'KOSDAQ' | 'KONEX' | 'ETF'
  closePrice: number // priceDate의 종가 (원)
  priceDate: string // 'YYYY-MM-DD' 종가 기준일 (보통 전 영업일)
}

// 통화 하나의 환율 (GET /api/exchange-rates/latest). rate = 1 외화당 원화 (엔화도 1엔 기준)
export interface ExchangeRate {
  currency: string
  rateDate: string // 'YYYY-MM-DD' 고시일
  rate: number
}

// 자동 갱신 상태 (GET /api/market-data/status). 인증키 값은 오지 않고 "설정됐는지"만 온다
export interface MarketDataStatus {
  stockPricesEnabled: boolean
  exchangeRatesEnabled: boolean
  latestPriceDate?: string // 저장된 가장 최근 종가 기준일 (없으면 undefined)
  latestRateDate?: string
  securityCount: number
}
