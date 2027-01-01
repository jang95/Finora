import { useRef, type ChangeEvent, type ComponentProps, type SyntheticEvent } from 'react'
import { Input } from '@/components/ui/input'
import { editNumberText, stripLeadingZeros, withCommas } from '@/utils/decimal'

// 쉼표를 넣어 보여주는 숫자 입력칸. 소수도 받는다 (주식 수량·단가·환율·수수료율). 원 단위 금액은 이것을 감싼 AmountInput을 쓴다.
// 값(value)은 '72000.5' 같은 문자열, 화면에는 정수 부분에만 쉼표를 넣어 '72,000.5'로 보여준다.
// 문자열로 들고 있는 이유: 숫자(number)로 바꾸면 입력 중인 '72000.'(점까지만 친 상태)이 72000이 되어 점이 사라진다.
type DecimalInputProps = Omit<ComponentProps<typeof Input>, 'value' | 'onChange' | 'onBlur' | 'onSelect'> & {
  value: string
  onChange: (value: string) => void
  maxDecimals: number // 소수 몇째 자리까지 받을지 (Backend 검사와 맞춘다). 0이면 정수만
}

function DecimalInput({ value, onChange, maxDecimals, ...rest }: DecimalInputProps) {
  // 지금 글자를 선택해 두었는지. 글자가 바뀐 뒤(handleChange)에는 선택이 이미 풀려 있어서, 선택이 바뀔 때마다 미리 적어 둔다.
  // 화면에 그리는 값이 아니라서 useState 대신 useRef에 둔다 (useRef 설명은 StatisticsPage 참고)
  const hasSelectionRef = useRef(false)

  // React의 onSelect는 키보드·마우스·터치로 선택이나 커서가 바뀔 때마다 불린다
  function handleSelect(event: SyntheticEvent<HTMLInputElement>) {
    const { selectionStart, selectionEnd } = event.currentTarget
    hasSelectionRef.current = selectionStart !== selectionEnd
  }

  // [커서를 제자리에 두기] 칠 때마다 쉼표를 다시 붙이면 칸의 글자가 통째로 바뀌고, 그러면 브라우저는 커서를 맨 끝으로 보낸다.
  // 그대로 두면 '12,500'의 5를 지우고 6을 쳤을 때 6이 맨 끝에 붙어 '12,006'이 된다.
  // 그래서 정리한 글자와 커서를 여기서 먼저 칸에 쓴다. React는 다시 그릴 때 칸의 글자가 이미 같으면 건드리지 않아서 커서가 남는다.
  function handleChange(event: ChangeEvent<HTMLInputElement>) {
    const input = event.target
    const edited = editNumberText({
      raw: input.value,
      caret: input.selectionEnd ?? input.value.length,
      previous: value,
      hadSelection: hasSelectionRef.current,
      // instanceof: 이 이벤트가 InputEvent인지 확인하면 그 뒤로 inputType을 쓸 수 있다 (C#의 is와 같다)
      inputType: event.nativeEvent instanceof InputEvent ? event.nativeEvent.inputType : '',
      maxDecimals,
    })

    if (input.value !== edited.text) {
      input.value = edited.text
      input.setSelectionRange(edited.caret, edited.caret)
    }
    onChange(edited.value)
  }

  // 첫 숫자를 지우고 떠나면 앞에 0이 남을 수 있다 ('10,500' → '0,500'). 이때 정리한다 (editNumberText 설명 참고)
  function handleBlur() {
    const tidy = stripLeadingZeros(value)
    if (tidy !== value) onChange(tidy)
  }

  return (
    <Input
      // inputMode="decimal": 휴대폰에서 소수점이 있는 숫자 키보드를 띄운다 (numeric은 점이 없을 수 있다)
      inputMode="decimal"
      autoComplete="off"
      placeholder="0"
      {...rest}
      value={withCommas(value)}
      onSelect={handleSelect}
      onChange={handleChange}
      onBlur={handleBlur}
    />
  )
}

export default DecimalInput
