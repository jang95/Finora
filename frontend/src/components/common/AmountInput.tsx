import type { ComponentProps } from 'react'
import DecimalInput from '@/components/common/DecimalInput'

// 원 단위 금액 입력칸 (거래·고정 지출·계좌·저금). 소수를 받지 않는 DecimalInput이고, 쉼표와 커서는 모두 그쪽에서 처리한다.
// 값(value)에는 숫자만 두고('52340000') 보이는 글자만 꾸민다('52,340,000'). 그래서 저장할 때 Number(value)를 그대로 쓸 수 있다.
type AmountInputProps = Omit<ComponentProps<typeof DecimalInput>, 'maxDecimals'>

function AmountInput({ value, ...rest }: AmountInputProps) {
  return (
    <DecimalInput
      // type="number" 대신 text + inputMode="numeric": 모바일에서 숫자 키패드가 뜨고,
      // number 입력칸의 마우스 휠로 값이 바뀌는 문제·'e' 입력 허용 문제가 없다.
      inputMode="numeric"
      // pattern: 0이 아닌 숫자가 하나는 있어야 한다 (1원 이상). 맞지 않으면 브라우저가 제출을 막는다.
      // 쉼표를 넣어 보여 주므로 쉼표도 허용한다. 첫 숫자를 지운 직후('0,500')에 저장할 수도 있어서 0으로 시작해도 된다.
      pattern="[0-9,]*[1-9][0-9,]*"
      {...rest}
      maxDecimals={0}
      // 외화 배당을 원화로 바꾼 수입처럼 소수가 있는 금액은 반올림해서 보여주기만 한다. 고치지 않고 저장하면 원래 금액이 그대로 남는다
      value={value.includes('.') ? Number(value).toFixed(0) : value}
    />
  )
}

export default AmountInput
