// 주식 (결정 D31). Backend 응답 DTO(StockDtos.cs)와 이름·형태를 맞춘다.
// 금액·수량·손익은 모두 Backend가 decimal로 계산한 값이라 화면은 표시만 한다 (CLAUDE.md 규칙).
// Backend는 null인 값을 JSON에서 뺀다(Program.cs WhenWritingNull) → TypeScript에서는 ?(없으면 undefined)로 받는다.

// 거래 종류: 매수 / 매도 / 배당
export type StockTradeType = 'Buy' | 'Sell' | 'Dividend'

// Record<K, V>: K의 모든 값을 키로 갖는 객체 타입. 종류를 하나 더 만들면 여기 라벨이 빠졌다고 에러가 나서 놓치지 않는다
export const TRADE_TYPE_LABELS: Record<StockTradeType, string> = {
  Buy: '매수',
  Sell: '매도',
  Dividend: '배당',
}

// 고를 수 있는 거래 통화 (Backend StockService.SupportedCurrencies와 같다). 외화 종목은 거래마다 환율을 적는다 (결정 D31 ⑥)
export const CURRENCY_OPTIONS = [
  { code: 'KRW', label: '원화 (KRW)' },
  { code: 'USD', label: '미국 달러 (USD)' },
  { code: 'JPY', label: '일본 엔 (JPY)' },
  { code: 'EUR', label: '유로 (EUR)' },
  { code: 'CNY', label: '중국 위안 (CNY)' },
  { code: 'HKD', label: '홍콩 달러 (HKD)' },
] as const

// 현재가(원화 종목) 또는 지금 환율(외화 종목)을 어디서 가져오는지 (결정 D37)
// - Manual: 직접 입력한 값
// - Auto: 공용 시세. 원화 종목은 전일 종가(금융위원회), 외화 종목은 매매기준율(한국수출입은행)
export type PriceSource = 'Manual' | 'Auto'

export interface Stock {
  id: number
  accountId: number
  accountName: string // 증권 계좌 이름
  name: string
  symbol?: string // 종목코드 (선택)
  currency: string // 거래 통화 (KRW, USD ...). 현재가·평균매수가·거래 단가는 이 통화, 그 밖의 금액은 모두 원화
  currentPrice?: number // 직접 입력한 현재가 (종목 통화). 없으면 평가금액·평가손익도 없다
  currentExchangeRate?: number // 외화 종목의 지금 환율 (1 외화 = ? 원). 없으면 원화 평가를 못 한다
  averageExchangeRate?: number // 외화 종목의 매입환율 (보유분을 평균 몇 원에 샀는지)
  nativeUnrealizedProfit?: number // 외화 기준 평가손익 (환율 변화를 뺀 주가만의 손익)
  nativeReturnRate?: number
  priceUpdatedAt?: string // 현재가를 입력한 시각 (UTC, ISO 문자열)
  feeRate: number // 수수료율(%). 평가손익의 "지금 팔면 낼 수수료" 추정에 쓴다
  sellTaxRate: number // 매도 세금률(%)
  quantity: number // 보유수량. 0이면 다 판 종목
  averagePrice: number // 평균매수가 (종목 통화. 이동평균법, 수수료 제외 — 키움 잔고 "매입가"와 같은 식)
  costBasis: number // 매입금액 = 평균매수가 × 보유수량
  realizedProfit: number // 실현손익 (판 것에서 확정된 손익)
  dividendIncome: number // 받은 배당 (세후)
  marketValue?: number // 평가금액 = 현재가 × 보유수량
  unrealizedProfit?: number // 평가손익 (지금 팔면 낼 수수료·세금까지 뺀 값)
  returnRate?: number // 수익률(%) = 평가손익 ÷ 매입금액 × 100
  priceSource: PriceSource
  priceDate?: string // 'YYYY-MM-DD'. 원화 종목의 현재가가 자동 시세(전일 종가)일 때 그 기준일. 없으면 직접 입력한 값
  exchangeRateDate?: string // 'YYYY-MM-DD'. 외화 종목의 지금 환율이 자동 환율일 때 그 고시일
}

// 종목 등록·수정 입력값. 비율을 보내지 않으면 등록은 기본값(수수료 0.015%, 세금 0.20%), 수정은 지금 값 유지
export interface StockInput {
  accountId: number
  name: string
  symbol?: string
  currency?: string // 보내지 않으면 등록은 KRW, 수정은 지금 통화
  currentPrice?: number // 보내지 않으면 "현재가 없음"으로 저장한다
  currentExchangeRate?: number // 외화 종목만
  feeRate?: number
  sellTaxRate?: number
  // 보내지 않으면 등록은 Manual, 수정은 지금 값 유지.
  // Auto면 원화 종목은 currentPrice, 외화 종목은 currentExchangeRate를 Backend가 무시한다 (자동 값이 대신 쓰인다)
  priceSource?: PriceSource
}

export interface StockTrade {
  id: number
  date: string // 'YYYY-MM-DD'
  type: StockTradeType
  quantity: number // 매수·매도만. 배당은 0
  price: number // 매수·매도만. 배당은 0
  amount: number // 배당만 (세전 배당금). 매수·매도는 0
  fee: number
  tax: number
  memo?: string
  netAmount: number // 이 거래로 증권 계좌 예수금이 바뀐 원화 금액 (매수는 음수)
  exchangeRate?: number // 외화 종목의 거래 환율
  transactionId?: number // 배당을 가계부 수입으로도 기록했으면 그 거래 Id
  categoryId?: number
  categoryName?: string
}

// 거래 입력값. 종류에 맞는 칸만 보낸다 (배당이면 quantity·price 없음)
export interface StockTradeInput {
  date: string
  type: StockTradeType
  quantity?: number
  price?: number
  amount?: number
  fee?: number
  tax?: number
  memo?: string
  recordAsIncome?: boolean // 배당을 가계부 수입으로도 기록할지
  categoryId?: number // 배당 수입 카테고리. 없으면 "배당" 카테고리
  exchangeRate?: number // 외화 종목은 필수 (1 외화 = ? 원)
}

export interface StockDetail {
  stock: Stock
  trades: StockTrade[] // 최근 거래 먼저
}

// 투자 화면 합계 (GET /api/stocks/summary)
export interface StockSummary {
  marketValue: number // 보유 종목 평가금액 합계 (현재가 없는 종목은 매입금액으로)
  costBasis: number
  unrealizedProfit: number // 현재가가 있는 종목만
  returnRate?: number // 현재가가 있는 종목이 없으면 undefined
  realizedProfit: number
  dividendIncome: number
  unpricedCount: number // 현재가를 입력하지 않은 보유 종목 수
}
