import type { ComponentProps } from 'react'
import { Input } from '@/components/ui/input'

// 저장할 수 있는 날짜 범위. Backend의 DateRules와 같은 값이다 (화면 검사는 편의용이고 최종 검사는 Backend가 한다)
const MIN_DATE = '2000-01-01'
const MAX_DATE = '2100-12-31'

// 날짜 입력칸. 저장하는 날짜를 받는 칸은 모두 이것을 쓴다.
// 연도 칸에 '26'만 치면 브라우저는 서기 26년('0026-07-15')으로 본다. 그런 거래는 조회 범위 밖이라 저장하고 나면 보이지 않는다.
// min·max를 벗어난 날짜는 저장을 누를 때 브라우저가 막고 이유를 보여준다.
type DateInputProps = Omit<ComponentProps<typeof Input>, 'type' | 'min' | 'max'> & {
  // 범위를 더 좁힐 때 준다. 예: max={getToday()}면 오늘까지. 위의 범위보다 넓힐 수는 없다
  min?: string
  max?: string
  // 2000년 전 날짜도 받는 칸에만 준다 (저금 가입일). Backend도 그 날짜부터 받아야 한다
  earliest?: string
}

function DateInput({ min = '', max = '', earliest = MIN_DATE, ...rest }: DateInputProps) {
  return (
    <Input
      {...rest}
      type="date"
      // 'YYYY-MM-DD'는 자릿수가 같아서 문자열끼리 비교해도 날짜 순서와 같다.
      // 빈 값이나 범위 밖 값(다른 날짜 칸을 비웠거나 고치는 중일 때)이 오면 기본 범위를 쓴다
      min={min > earliest ? min : earliest}
      max={max !== '' && max < MAX_DATE ? max : MAX_DATE}
    />
  )
}

export default DateInput
