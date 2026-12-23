import type { ComponentProps } from 'react'
import { NativeSelect, NativeSelectOption } from '@/components/ui/native-select'
import type { Account } from '@/types/asset'

// 계좌 선택 칸. 거래 입력(보내는·받는 계좌)과 저금 기록 입력(결정 D35)이 같은 모양을 쓰려고 common으로 뺐다.
// ComponentProps<typeof NativeSelect>: NativeSelect가 받는 props 타입을 그대로 가져온다.
// Omit으로 value/onChange만 빼고 우리 방식(문자열 값을 바로 넘김)으로 다시 정의한다. 나머지(id, aria-*)는 그대로 전달.
// [교집합 타입] A & B: A의 속성과 B의 속성을 모두 가진 타입. interface의 extends와 비슷하다.
//   interface는 Omit<...> 같은 계산된 타입을 이어 붙이기 불편해서 여기서는 type + & 를 썼다.
type AccountSelectProps = Omit<ComponentProps<typeof NativeSelect>, 'value' | 'onChange'> & {
  accounts: Account[]
  value: string
  onChange: (value: string) => void
}

// ...rest: 위에서 꺼내고 남은 나머지 props를 한 객체로 모은다. 그대로 NativeSelect에 넘긴다.
// required: 이체는 꼭 골라야 하고, 수입·지출은 안 골라도 된다. 첫 항목의 글자로 그 차이를 알려준다
function AccountSelect({ accounts, value, onChange, required, ...rest }: AccountSelectProps) {
  return (
    <NativeSelect
      {...rest}
      className="w-full"
      required={required}
      value={value}
      onChange={(event) => onChange(event.target.value)}
    >
      <NativeSelectOption value="">{required ? '선택하세요' : '선택 안 함'}</NativeSelectOption>
      {accounts.map((a) => (
        <NativeSelectOption key={a.id} value={a.id}>
          {a.isActive ? a.name : `${a.name} (사용 안 함)`}
        </NativeSelectOption>
      ))}
    </NativeSelect>
  )
}

export default AccountSelect
