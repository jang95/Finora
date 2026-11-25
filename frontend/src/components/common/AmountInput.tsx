import type { ComponentProps } from 'react'
import { Input } from '@/components/ui/input'
import { formatAmount } from '@/utils/format'

// 원 단위 금액 입력칸. 값(value)은 숫자만 든 문자열('52340000'), 화면에는 쉼표를 넣어 보여준다('52,340,000').
// 거래 폼(TransactionFormDialog)의 금액 칸과 같은 방식이다 — inputMode·pattern·replace 설명은 그곳 참고.
// 저금 폼에는 금액 칸이 여러 개(목표 금액·월 납입액·기존 금액)라 컴포넌트로 뺐다.
type AmountInputProps = Omit<ComponentProps<typeof Input>, 'value' | 'onChange'> & {
  value: string
  onChange: (value: string) => void
}

function AmountInput({ value, onChange, ...rest }: AmountInputProps) {
  return (
    <Input
      inputMode="numeric"
      autoComplete="off"
      pattern="[1-9][0-9,]*"
      placeholder="0"
      {...rest}
      value={value === '' ? '' : formatAmount(Number(value))}
      onChange={(event) => onChange(event.target.value.replace(/\D/g, '').slice(0, 13))}
    />
  )
}

export default AmountInput
