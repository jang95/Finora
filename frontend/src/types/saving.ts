// 저금 (결정 D24). Backend 응답 DTO(SavingResponses.cs)와 이름·형태를 맞춘다.
// enum은 Backend가 문자열로 보낸다 (Program.cs JsonStringEnumConverter) → TypeScript에서는 문자열 union 타입으로 받는다.

// 종류: 자유저금 / 적금 / 예금 / 청약(주택청약, 결정 D33 — 만기 없음, 출금 없이 해지만, 구간 금리)
export type SavingKind = 'Free' | 'Installment' | 'Deposit' | 'Housing'
// 적금 납입 방식: 정액 / 자유적립 / 26주형(매주 증액)
export type SavingPaymentType = 'Fixed' | 'Flexible' | 'WeeklyIncreasing'
// 이자 방식: 단리 / 월복리
export type InterestMethod = 'Simple' | 'MonthlyCompound'
// 이자 과세 유형 (결정 D32): 일반과세 / 상호금융 저율과세 / 세금우대 / 비과세. 세율 숫자는 Backend가 유형·가입일로 계산한다
export type SavingTaxType = 'General' | 'MutualLowRate' | 'Preferential' | 'TaxFree'
// 상태: 진행 중 / 완료(달성·만기 수령·해지) / 보관
export type SavingStatus = 'Active' | 'Completed' | 'Archived'

// Backend SavingCalculator가 계산한 값. 그 종류에서 의미 없는 값은 JSON에서 빠진다(→ undefined).
// 금액·비율은 모두 Backend decimal로 계산된 결과라 화면은 표시만 한다 (CLAUDE.md 규칙).
export interface SavingCalculation {
  paidPrincipal: number // 지금까지 넣은 원금 (이자 제외)
  expectedPrincipal?: number // 만기 예상 원금
  expectedInterest?: number // 만기 예상 이자 (세전)
  expectedTax?: number
  expectedReceive?: number // 만기 예상 수령액 (세후)
  amountProgress?: number // 금액 진행률(%) — 자유저금(목표 대비), 정액·26주 적금
  timeProgress?: number // 기간 진행률(%) — 시작일~만기일(목표일)
  monthlyRequired?: number // 자유저금: 목표일까지 남은 달마다 넣어야 하는 돈
  plannedToDate?: number
  planDifference?: number // 양수 = 계획보다 앞섬, 음수 = 뒤처짐
  // 청약만: 오늘 해지하면 새로 넣은 돈에 붙는 금리(%). 이때 expected… 값은 "만기"가 아니라 "오늘 해지하면" 기준
  housingRate?: number
}

export interface Saving {
  id: number
  name: string
  kind: SavingKind
  bankName?: string
  targetAmount?: number // 자유저금 목표 금액
  startDate: string // 'YYYY-MM-DD'
  maturityDate?: string // 적금·예금은 만기일, 자유저금은 목표일(선택)
  interestRate?: number // 연이율(%)
  interestMethod: InterestMethod
  taxType: SavingTaxType
  isHighIncome: boolean // 상호금융: 총급여 7천만 원 초과(농어민 조합원 아님)
  isYouthHousing: boolean // 청약: 청년 주택드림 청약통장
  taxRate: number // 실제 적용 세율(%) — Backend가 taxType·가입일·isHighIncome으로 계산
  paymentType?: SavingPaymentType
  plannedAmount?: number
  status: SavingStatus
  memo?: string
  balance: number // 현재 금액 = 기존 금액 + 입금 + 이자 − 출금 (Backend 계산)
  calculation: SavingCalculation
}

// 기간별 저금 합계 (GET /api/savings/summary?from&to)
export interface SavingsSummary {
  from: string
  to: string
  deposited: number
  withdrawn: number
  interest: number
  netSaved: number // 이번 기간 저금 = 입금 + 이자 − 출금 (기존 금액 제외)
  totalBalance: number // to 날짜까지 모든 저금의 현재 금액 합계
  protectionWarnings: ProtectionWarning[] // 예금자보호 한도를 넘는 금융기관만
}

// 예금자보호 한도를 넘은 금융기관 하나
export interface ProtectionWarning {
  bankName: string
  balance: number // 그 금융기관의 현재 금액 합계
  limit: number // 보호 한도 (1억 원)
  excess: number // 한도를 넘는 금액
}

// 화면에 보여줄 한국어 이름표.
// Record<K, V>: K의 모든 값을 키로 갖는 객체 타입. 종류를 하나 추가하면 여기 빠진 곳을 TypeScript가 에러로 알려준다.
export const SAVING_KIND_LABELS: Record<SavingKind, string> = {
  Free: '자유저금',
  Installment: '적금',
  Deposit: '예금',
  Housing: '청약',
}

export const PAYMENT_TYPE_LABELS: Record<SavingPaymentType, string> = {
  Fixed: '정액',
  Flexible: '자유적립',
  WeeklyIncreasing: '26주',
}

export const TAX_TYPE_LABELS: Record<SavingTaxType, string> = {
  General: '일반과세',
  MutualLowRate: '상호금융 저율과세',
  Preferential: '세금우대',
  TaxFree: '비과세',
}

// 저금 등록·수정 요청 (POST/PUT /api/savings, SaveSavingRequest). 종류에 맞지 않는 칸은 보내지 않는다(undefined → JSON에서 빠짐).
// openingAmount: 이미 가입해 진행 중인 상품의 기존 금액 (결정 D24 — 기간별 저금 합계에서는 빠진다)
export interface SavingInput {
  name: string
  kind: SavingKind
  bankName?: string
  targetAmount?: number
  startDate: string
  maturityDate?: string
  interestRate?: number
  interestMethod?: InterestMethod
  taxType?: SavingTaxType
  isHighIncome?: boolean
  isYouthHousing?: boolean
  paymentType?: SavingPaymentType
  plannedAmount?: number
  memo?: string
  openingAmount?: number
}

// 저금 기록 종류: 기존 금액 / 입금 / 출금 / 이자
export type SavingEntryType = 'Opening' | 'Deposit' | 'Withdrawal' | 'Interest'

export const ENTRY_TYPE_LABELS: Record<SavingEntryType, string> = {
  Opening: '기존 금액',
  Deposit: '입금',
  Withdrawal: '출금',
  Interest: '이자',
}

// 저금 기록 한 건. 이자를 가계부 수입으로도 기록했으면 그 거래의 id·카테고리가 함께 온다
// 입금·출금에 계좌를 연결했으면 그 계좌 id·이름도 온다 (결정 D35)
export interface SavingEntry {
  id: number
  date: string
  type: SavingEntryType
  amount: number // 항상 양수. 더하기/빼기는 type으로 구분한다
  memo?: string
  transactionId?: number
  categoryId?: number
  categoryName?: string
  accountId?: number
  accountName?: string
}

// 상세 (GET /api/savings/{id}): 저금 + 기록 목록(최신 날짜가 위)
export interface SavingDetail {
  saving: Saving
  entries: SavingEntry[]
  balanceHistory: SavingBalancePoint[]
  weeklyPlan?: SavingWeek[] // 진행 중인 26주형 적금만
}

// 26주 계획표의 한 주. 상태: 납입함 / 밀림 / 이번 주 / 예정 (Backend가 넣은 원금을 1주차부터 채워서 정한다)
export type SavingWeekStatus = 'Paid' | 'Missed' | 'Current' | 'Upcoming'

export interface SavingWeek {
  week: number
  date: string
  amount: number // 그 주에 넣을 금액
  total: number // 그 주까지의 합계
  status: SavingWeekStatus
}

// 누적 그래프의 점 하나: 그날 기록을 모두 반영한 뒤의 금액 (오래된 날짜부터, 기록이 있는 날만)
export interface SavingBalancePoint {
  date: string
  balance: number
}

// 기록 추가·수정 요청 (SaveSavingEntryRequest). 기존 금액(Opening)은 여기로 보내지 않는다 (저금 등록·수정의 openingAmount로)
// recordAsIncome: 이자일 때만 — 가계부 수입으로도 기록할지 (결정 D24, 기본 켬)
// accountId: 입금·출금일 때만 (선택, 결정 D35) — 입금은 이 계좌에서 빠지고, 출금은 이 계좌로 들어온다
export interface SavingEntryInput {
  date: string
  type: Exclude<SavingEntryType, 'Opening'>
  amount: number
  memo?: string
  recordAsIncome?: boolean
  accountId?: number
}

// 만기 수령·중도해지 요청 (POST /api/savings/{id}/close). 적금·예금만.
// interest: 실제로 받은 이자(세후, 선택). 있으면 이자 기록(+ 가계부 수입)을 만들고, 남은 금액 전부를 출금으로 기록한 뒤 완료로 바꾼다
export interface CloseSavingInput {
  type: 'Maturity' | 'Cancel'
  date: string
  interest?: number
  recordInterestAsIncome?: boolean
  accountId?: number // 받은 돈이 들어간 계좌 (선택, 결정 D35). 만들어지는 출금 기록에만 연결된다
}

// 이미 가입한 적금(정액·26주형)의 기존 금액 추정 (GET /api/savings/opening-estimate)
export interface OpeningEstimateInput {
  paymentType: Exclude<SavingPaymentType, 'Flexible'> // 자유적립은 추정할 수 없다 (총액 직접 입력)
  plannedAmount: number
  startDate: string
  maturityDate: string
  count?: number // 비우면 오늘까지 돌아온 회차로 계산
}

export interface OpeningEstimate {
  count: number // 계산에 쓴 회차
  totalCount: number // 전체 납입 횟수 (정액 12개월 → 12, 26주형 → 26)
  amount: number // 그 회차까지 넣은 원금 (Backend decimal 계산)
}
