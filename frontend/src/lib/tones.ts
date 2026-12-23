// 아이콘 배지 색 묶음 (옅은 배경 + 같은 색 아이콘). 저금 상세 타일·기록, 통계 위젯 머리글에서 같이 쓴다.
//
// Tailwind는 빌드할 때 코드에 "통째로 적힌" 클래스 이름만 찾아서 만든다.
// 그래서 `bg-${color}/15`처럼 조합하면 안 되고, 이렇게 완성된 이름을 표로 둔다.
// chart-* 색은 색각 이상 검사를 거친 차트 팔레트라 서로 잘 구분된다 (design-system.md)
export const TONE_CLASSES = {
  blue: 'bg-chart-1/15 text-chart-1',
  orange: 'bg-chart-2/15 text-chart-2',
  green: 'bg-chart-3/15 text-chart-3',
  yellow: 'bg-chart-4/15 text-chart-4',
  pink: 'bg-chart-5/15 text-chart-5',
  income: 'bg-income/10 text-income',
  expense: 'bg-expense/10 text-expense',
  primary: 'bg-primary/10 text-primary',
} as const

// keyof typeof TONE_CLASSES: 위 표의 키 이름들('blue' | 'orange' | ...)만 받는 타입을 자동으로 만든다
export type Tone = keyof typeof TONE_CLASSES

// 투자 손익 글자색. MoneyText tone="profit"과 같은 규칙(한국식: 이익 빨강 text-gain, 손실 파랑 text-loss, 결정 D9).
// 금액이 아닌 수익률(%)처럼 MoneyText를 못 쓰는 곳에 쓴다. 0이면 기본 글자색(undefined → cn이 무시)
export function profitClass(value: number): string | undefined {
  if (value > 0) return 'text-gain'
  if (value < 0) return 'text-loss'
  return undefined
}
