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

export interface Stock {
  id: number
  accountId: number
  accountName: string // 증권 계좌 이름
  name: string
  symbol?: string // 종목코드 (선택)
  currentPrice?: number // 직접 입력한 현재가. 없으면 평가금액·평가손익도 없다
  priceUpdatedAt?: string // 현재가를 입력한 시각 (UTC, ISO 문자열)
  feeRate: number // 수수료율(%). 평가손익의 "지금 팔면 낼 수수료" 추정에 쓴다
  sellTaxRate: number // 매도 세금률(%)
  quantity: number // 보유수량. 0이면 다 판 종목
  averagePrice: number // 평균매수가 (이동평균법, 수수료 제외 — 키움 잔고 "매입가"와 같은 식)
  costBasis: number // 매입금액 = 평균매수가 × 보유수량
  realizedProfit: number // 실현손익 (판 것에서 확정된 손익)
  dividendIncome: number // 받은 배당 (세후)
  marketValue?: number // 평가금액 = 현재가 × 보유수량
  unrealizedProfit?: number // 평가손익 (지금 팔면 낼 수수료·세금까지 뺀 값)
  returnRate?: number // 수익률(%) = 평가손익 ÷ 매입금액 × 100
}

// 종목 등록·수정 입력값. 비율을 보내지 않으면 등록은 기본값(수수료 0.015%, 세금 0.20%), 수정은 지금 값 유지
export interface StockInput {
  accountId: number
  name: string
  symbol?: string
  currentPrice?: number // 보내지 않으면 "현재가 없음"으로 저장한다
  feeRate?: number
  sellTaxRate?: number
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
  netAmount: number // 이 거래로 증권 계좌 예수금이 바뀐 금액 (매수는 음수)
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
