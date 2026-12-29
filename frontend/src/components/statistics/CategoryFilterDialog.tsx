import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ListFilter } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle, DialogTrigger } from '@/components/ui/dialog'
import { Label } from '@/components/ui/label'
import { Switch } from '@/components/ui/switch'
import { cn } from '@/lib/utils'
import { categoriesQueryKey, getCategories, setCategoryExcluded } from '@/services/categoryService'
import { transactionsQueryKey } from '@/services/transactionService'
import { flattenCategoryTree } from '@/utils/categoryTree'

// 순위 통계에서 뺄 카테고리를 고르는 버튼 + 팝업 (결정 D43).
// 카테고리 비중·카테고리별 지출·월별 추이·큰 지출 위젯이 같이 쓴다. 설정은 서버에 하나만 있어서 네 곳에 함께 적용된다.
function CategoryFilterDialog() {
  const queryClient = useQueryClient()
  const categoriesQuery = useQuery({ queryKey: categoriesQueryKey, queryFn: getCategories })
  const categories = (categoriesQuery.data ?? []).filter((c) => c.type === 'Expense')
  const excludedIds = new Set(categories.filter((c) => c.excludedFromStatistics).map((c) => c.id))

  // 스위치를 누를 때마다 바로 저장한다 ([useMutation] 설명은 StatisticsPage 참고)
  const { mutate, isPending, error } = useMutation({
    mutationFn: ({ id, excluded }: { id: number; excluded: boolean }) => setCategoryExcluded(id, excluded),
    // 통계 데이터의 이름표는 모두 ['transactions'] 아래라, 이것을 invalidate하면 순위·비율을 다시 불러온다.
    // Promise를 return하면 다시 불러오기가 끝날 때까지 isPending이 유지된다 → 그동안 스위치를 잠가 둔다
    onSuccess: () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: categoriesQueryKey }),
        queryClient.invalidateQueries({ queryKey: transactionsQueryKey }),
      ]),
  })

  // 상위 분류를 빼면 하위 분류도 함께 빠진다. 부모를 따라 올라가며 확인한다 (최대 3단계)
  const parentOf = new Map(categories.map((c) => [c.id, c.parentId]))
  function isParentExcluded(id: number): boolean {
    const parentId = parentOf.get(id) ?? null
    return parentId !== null && (excludedIds.has(parentId) || isParentExcluded(parentId))
  }

  return (
    <Dialog>
      <DialogTrigger asChild>
        <Button type="button" variant="outline" size="sm" aria-label={`통계 항목 선택, ${excludedIds.size}개 제외 중`}>
          <ListFilter />
          {excludedIds.size === 0 ? '항목' : `${excludedIds.size}개 제외`}
        </Button>
      </DialogTrigger>
      <DialogContent className="max-h-[90svh] overflow-y-auto">
        <DialogHeader>
          <DialogTitle>통계에 넣을 항목</DialogTitle>
          <DialogDescription className="break-keep">
            끄면 카테고리 비중, 카테고리별 지출, 월별 추이, 큰 지출에서 빠지고 다음 순위가 올라옵니다. 총지출과 가계부는 바뀌지 않습니다.
          </DialogDescription>
        </DialogHeader>
        {(error ?? categoriesQuery.error) && (
          <p role="alert" className="text-sm text-destructive">
            {(error ?? categoriesQuery.error)?.message}
          </p>
        )}
        <ul className="divide-y">
          {flattenCategoryTree(categories).map(({ category, depth }) => {
            const parentExcluded = isParentExcluded(category.id)
            return (
              // 들여쓰기로 단계를 보여준다. Tailwind는 클래스 이름을 통째로 써야 찾을 수 있어서 `pl-${n}`처럼 만들지 않는다
              <li key={category.id} className={cn('flex min-h-11 items-center gap-3', depth === 2 && 'pl-5', depth === 3 && 'pl-10')}>
                <Label htmlFor={`stat-category-${category.id}`} className="min-w-0 flex-1 py-3 break-words">
                  {category.name}
                </Label>
                <Switch
                  id={`stat-category-${category.id}`}
                  checked={!parentExcluded && !category.excludedFromStatistics}
                  disabled={isPending || parentExcluded}
                  onCheckedChange={(checked) => mutate({ id: category.id, excluded: !checked })}
                />
              </li>
            )
          })}
        </ul>
      </DialogContent>
    </Dialog>
  )
}

export default CategoryFilterDialog
