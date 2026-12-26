import type { ComponentProps } from 'react'
import { NativeSelect, NativeSelectOption } from '@/components/ui/native-select'
import type { Category, CategoryType } from '@/types/category'
import { flattenCategoryTree, getCategoryPath } from '@/utils/categoryTree'

// 카테고리 선택 칸. 거래 입력과 고정 지출 입력이 같은 모양을 쓰려고 common으로 뺐다 (props 타입 설명은 AccountSelect 참고)
type CategorySelectProps = Omit<ComponentProps<typeof NativeSelect>, 'value' | 'onChange'> & {
  categories: Category[]
  type: CategoryType // 수입/지출 중 어느 쪽 카테고리를 보여줄지
  value: string
  onChange: (value: string) => void
}

function CategorySelect({ categories, type, value, onChange, ...rest }: CategorySelectProps) {
  // 부모 바로 아래에 자식이 오는 트리 순서로 보여준다. 대분류·중분류도 고를 수 있다 (결정 D23)
  const options = flattenCategoryTree(categories.filter((c) => c.type === type))
  // 고른 카테고리의 전체 경로. 목록에는 가장 아래 이름만 보이므로, 여기서 어디에 속한 것인지 확인한다
  const path = value === '' ? [] : getCategoryPath(categories, Number(value))

  return (
    <>
      <NativeSelect
        {...rest}
        className="w-full"
        required
        value={value}
        onChange={(event) => onChange(event.target.value)}
      >
        {/* value=""인 첫 옵션 + required: 아무것도 안 고르면 제출이 막힌다 */}
        <NativeSelectOption value="">선택하세요</NativeSelectOption>
        {/* 기본 선택창(<select>)의 항목은 글자만 넣을 수 있어서, 들여쓰기는 공백 글자로 한다.
            '\u00A0'(줄바꿈 없는 공백): 보통 공백은 HTML이 여러 개를 하나로 합쳐 버리지만 이 공백은 그대로 남는다 */}
        {options.map(({ category, depth }) => (
          <NativeSelectOption key={category.id} value={category.id}>
            {depth === 1 ? category.name : `${'\u00A0'.repeat((depth - 1) * 4)}└ ${category.name}`}
          </NativeSelectOption>
        ))}
      </NativeSelect>
      {/* 하위 분류를 골랐을 때만 경로를 보여준다 (대분류만 고르면 경로가 이름과 같다) */}
      {path.length > 1 && <p className="text-sm text-muted-foreground">{path.join(' › ')}</p>}
    </>
  )
}

export default CategorySelect
