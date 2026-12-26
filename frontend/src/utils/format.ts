// 화면 표시용 포맷 함수. 값을 문자열로 바꾸기만 하고 금액 계산은 하지 않는다.

// Intl.NumberFormat: 브라우저 내장 숫자 포맷터. 'ko-KR'이면 3자리마다 , 를 넣는다.
// 만들 때 비용이 있어서 함수 밖에서 한 번만 만들고 재사용한다.
const moneyFormatter = new Intl.NumberFormat('ko-KR', { maximumFractionDigits: 0 })

// signDisplay: 'exceptZero' → 양수는 +, 음수는 -, 0은 부호 없이 표시
const signedMoneyFormatter = new Intl.NumberFormat('ko-KR', {
  maximumFractionDigits: 0,
  signDisplay: 'exceptZero',
})

const percentFormatter = new Intl.NumberFormat('ko-KR', {
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
  signDisplay: 'exceptZero',
})

// 52340000 → "52,340,000원"  (signed: true이면 "+325,000원")
export function formatMoney(amount: number, signed = false): string {
  const formatter = signed ? signedMoneyFormatter : moneyFormatter
  return `${formatter.format(amount)}원`
}

// weekday: 'short' → 한국어 요일 한 글자 (월, 화 ...)
const dateFormatter = new Intl.DateTimeFormat('ko-KR', {
  month: 'long',
  day: 'numeric',
  weekday: 'short',
})

// '2026-10-07' → "10월 7일 (수)"
// new Date('2026-10-07')은 UTC 자정으로 해석돼서 시간대에 따라 날짜가 하루 밀릴 수 있다.
// 그래서 숫자로 나눠서 로컬 날짜로 만든다. (month는 0부터 시작해서 -1)
export function formatDate(date: string): string {
  const [year, month, day] = date.split('-').map(Number)
  return dateFormatter.format(new Date(year, month - 1, day))
}

// 3.25 → "+3.25%"
export function formatPercent(value: number): string {
  return `${percentFormatter.format(value)}%`
}

// notation: 'compact' → 큰 수를 짧게. 'ko-KR'이면 만/억 단위를 쓴다. 차트 축처럼 자리가 좁은 곳에 쓴다.
const compactMoneyFormatter = new Intl.NumberFormat('ko-KR', {
  notation: 'compact',
  maximumFractionDigits: 1,
})

// 3800000 → "380만", 52340000 → "5234만"
export function formatMoneyCompact(amount: number): string {
  return compactMoneyFormatter.format(amount)
}

const ratioFormatter = new Intl.NumberFormat('ko-KR', { maximumFractionDigits: 1 })

// 비중 표시. 부호 없이 소수 첫째 자리까지. 35.4821 → "35.5%"
// hasAmount: 비율의 바탕 금액이 0원이 아닌지. Backend가 비율을 소수 첫째 자리로 반올림해서 보내므로(결정 D4)
//   아주 작은 비중(0.012%)은 0으로 온다. 금액이 있는데 0%로 보이면 틀린 정보라서 "<0.1%"로 쓴다
export function formatRatio(value: number, hasAmount = false): string {
  if (hasAmount && value < 0.1) return '<0.1%'
  return `${ratioFormatter.format(value)}%`
}

// 원 없이 숫자만. 달력 칸처럼 좁은 곳에 쓴다. 3800000 → "3,800,000"
export function formatAmount(amount: number): string {
  return moneyFormatter.format(amount)
}

const fullDateFormatter = new Intl.DateTimeFormat('ko-KR', { year: 'numeric', month: 'long', day: 'numeric' })

// 연도까지 표시. 만기일처럼 올해가 아닐 수 있는 날짜에 쓴다. '2027-05-01' → "2027년 5월 1일"
// (new Date 대신 숫자로 나누는 이유는 formatDate 설명 참고)
export function formatFullDate(date: string): string {
  const [year, month, day] = date.split('-').map(Number)
  return fullDateFormatter.format(new Date(year, month - 1, day))
}

// 요일 없이 월·일만. 시세 기준일 "12월 18일 기준"처럼 짧게 쓸 때. '2026-12-18' → "12월 18일"
export function formatMonthDay(date: string): string {
  const [, month, day] = date.split('-').map(Number)
  return `${month}월 ${day}일`
}

// 자리가 아주 좁은 곳(휴대폰의 대시보드 카드)에 쓰는 짧은 날짜. '2026-12-28' → "12/28"
export function formatShortDate(date: string): string {
  const [, month, day] = date.split('-').map(Number)
  return `${month}/${day}`
}

// 소수 여섯째 자리까지 (주식 수량·단가. 해외 소수점 거래는 0.5주처럼 소수가 있다)
const decimalFormatter = new Intl.NumberFormat('ko-KR', { maximumFractionDigits: 6 })

// 주식 수량. 20 → "20주", 0.5 → "0.5주"
export function formatQuantity(quantity: number): string {
  return `${decimalFormatter.format(quantity)}주`
}

// 소수가 있을 수 있는 숫자를 쉼표와 함께. 단가 71250.5 → "71,250.5"
export function formatDecimal(value: number): string {
  return decimalFormatter.format(value)
}

// 통화마다 포맷터를 한 번만 만들어 재사용한다 (Map: 통화 코드 → 포맷터)
const priceFormatters = new Map<string, Intl.NumberFormat>()

// 종목 통화의 가격. 원화는 "71,250.5원", 외화는 통화 기호와 함께 "US$210.50", "JP¥1,500"
// style: 'currency'면 통화마다 기본 소수 자리(달러 2, 엔 0)를 쓴다. 단가는 소수 주처럼 잘게 적을 수 있어 Backend와 같이 여섯째 자리까지 보여준다
export function formatPrice(amount: number, currency: string): string {
  if (currency === 'KRW') return `${formatDecimal(amount)}원`
  let formatter = priceFormatters.get(currency)
  if (formatter === undefined) {
    formatter = new Intl.NumberFormat('ko-KR', { style: 'currency', currency, maximumFractionDigits: 6 })
    priceFormatters.set(currency, formatter)
  }
  return formatter.format(amount)
}

// 외화 손익처럼 +/- 부호가 필요한 외화 금액. 53.85 → "+US$53.85"
export function formatSignedPrice(amount: number, currency: string): string {
  const text = formatPrice(Math.abs(amount), currency)
  if (amount > 0) return `+${text}`
  if (amount < 0) return `-${text}`
  return text
}

const exchangeRateFormatter = new Intl.NumberFormat('ko-KR', { maximumFractionDigits: 4 })

// 환율 (1 외화 = ? 원). 1350.5 → "1,350.5원"
export function formatExchangeRate(rate: number): string {
  return `${exchangeRateFormatter.format(rate)}원`
}

const dateTimeFormatter = new Intl.DateTimeFormat('ko-KR', {
  year: 'numeric',
  month: 'long',
  day: 'numeric',
  hour: '2-digit',
  minute: '2-digit',
})

// 서버 시각(UTC, ISO 문자열) → 이 기기 시간대의 "2026년 12월 20일 오후 02:30".
// 날짜만 있는 'YYYY-MM-DD'와 달리 시각까지 있는 값은 new Date()로 바로 읽어도 된다 (끝의 Z = UTC라는 표시).
// Z나 +09:00 같은 시간대 표시가 없으면 브라우저가 로컬 시각으로 읽어 9시간 어긋나므로 Z를 붙인다
export function formatDateTime(iso: string): string {
  return dateTimeFormatter.format(parseServerDateTime(iso))
}

// 서버 시각(UTC ISO 문자열) → Date. 시간대 표시가 없으면 Z를 붙여 UTC로 읽는다 (formatDateTime 설명 참고).
// "몇 분째"처럼 지금 시각과 빼야 할 때 쓴다 (AiMonthlyAnalysisCard)
export function parseServerDateTime(iso: string): Date {
  const hasZone = /(Z|[+-]\d{2}:\d{2})$/.test(iso)
  return new Date(hasZone ? iso : `${iso}Z`)
}
