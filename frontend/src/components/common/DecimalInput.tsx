import type { ComponentProps } from 'react'
import { Input } from '@/components/ui/input'

// 소수를 받는 숫자 입력칸 (주식 수량·단가·수수료율). AmountInput(원 단위 정수)과 같은 방식이지만 소수점을 허용한다.
// 값(value)은 '72000.5' 같은 문자열, 화면에는 정수 부분에만 쉼표를 넣어 '72,000.5'로 보여준다.
// 문자열로 들고 있는 이유: 숫자(number)로 바꾸면 입력 중인 '72000.'(점까지만 친 상태)이 72000이 되어 점이 사라진다.
type DecimalInputProps = Omit<ComponentProps<typeof Input>, 'value' | 'onChange'> & {
  value: string
  onChange: (value: string) => void
  maxDecimals: number // 소수 몇째 자리까지 받을지 (Backend 검사와 맞춘다)
}

function DecimalInput({ value, onChange, maxDecimals, ...rest }: DecimalInputProps) {
  return (
    <Input
      // inputMode="decimal": 휴대폰에서 소수점이 있는 숫자 키보드를 띄운다 (numeric은 점이 없을 수 있다)
      inputMode="decimal"
      autoComplete="off"
      placeholder="0"
      {...rest}
      value={withCommas(value)}
      onChange={(event) => onChange(clean(event.target.value, maxDecimals))}
    />
  )
}

// '72,000.50' → 쉼표·글자를 빼고 첫 점만 남긴 뒤 소수 자리를 자른다 → '72000.50'
function clean(text: string, maxDecimals: number): string {
  const digitsAndDots = text.replace(/[^\d.]/g, '')
  // split('.'): 점을 기준으로 나눈다. 첫 조각이 정수, 나머지를 이어 붙인 것이 소수 (두 번째 점부터는 버린다)
  const [whole, ...fractions] = digitsAndDots.split('.')
  // 앞의 0 정리: "007" → "7". 0 하나는 남긴다("0", "0.5"). 점부터 치면 앞에 0을 붙인다(".5" → "0.5")
  // (?=\d): "뒤에 숫자가 더 있을 때만" 지운다는 조건 (앞을 보는 정규식, lookahead)
  const integer = (whole.replace(/^0+(?=\d)/, '') || (fractions.length > 0 ? '0' : '')).slice(0, 13) // 1조 미만 (Backend 상한)
  if (fractions.length === 0 || maxDecimals === 0) return integer
  return `${integer}.${fractions.join('').slice(0, maxDecimals)}`
}

// 정수 부분에 3자리마다 쉼표. 정규식 \B(?=(\d{3})+(?!\d)): "뒤에 숫자가 3의 배수 개 남은 자리"를 찾는다
function withCommas(value: string): string {
  const [whole, fraction] = value.split('.')
  const integer = whole.replace(/\B(?=(\d{3})+(?!\d))/g, ',')
  return fraction === undefined ? integer : `${integer}.${fraction}`
}

export default DecimalInput
