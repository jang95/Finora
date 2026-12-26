import { useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { CalendarClock, ChevronRight, Pause, Plus, Repeat } from 'lucide-react'
import MoneyText from '@/components/common/MoneyText'
import FixedExpenseFormDialog from '@/components/transaction/FixedExpenseFormDialog'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { TONE_CLASSES } from '@/lib/tones'
import { cn } from '@/lib/utils'
import { accountsQueryKey } from '@/services/assetService'
import {
  addFixedExpense,
  deleteFixedExpense,
  fixedExpensesQueryKey,
  getFixedExpenses,
  updateFixedExpense,
} from '@/services/fixedExpenseService'
import { transactionsQueryKey } from '@/services/transactionService'
import type { Account } from '@/types/asset'
import type { Category } from '@/types/category'
import type { FixedExpense, FixedExpenseInput } from '@/types/fixedExpense'
import { formatDate } from '@/utils/format'

interface FixedExpenseTabProps {
  // 입력 창의 선택 목록. 가계부 화면이 이미 불러온 것을 받아 쓴다
  categories: Category[]
  accounts: Account[]
}

// 가계부 "고정지출" 탭 (결정 D40): 한 달 합계, 목록, 등록·수정 팝업.
// 이 탭을 열 때만 화면에 만들어지므로(TabsContent) 목록도 그때 불러온다.
function FixedExpenseTab({ categories, accounts }: FixedExpenseTabProps) {
  const queryClient = useQueryClient()
  const listQuery = useQuery({ queryKey: fixedExpensesQueryKey, queryFn: getFixedExpenses })

  const [isFormOpen, setIsFormOpen] = useState(false)
  // 수정 중인 항목(null이면 새로 등록)과 formKey는 TransactionsPage 설명 참고
  const [editing, setEditing] = useState<FixedExpense | null>(null)
  const [formKey, setFormKey] = useState(0)

  function openForm(fixedExpense: FixedExpense | null) {
    setEditing(fixedExpense)
    setFormKey((key) => key + 1)
    setIsFormOpen(true)
  }

  // [invalidate] "이 이름표의 데이터는 낡았다"고 알리면 TanStack Query가 다시 불러온다 → 목록과 합계가 새 값으로 바뀐다
  async function refresh() {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: fixedExpensesQueryKey }),
      // 수정하면 밀린 결제가 가계부에 적힐 수 있고, 삭제하면 거래의 "고정" 표시가 사라진다. 계좌 잔액도 함께 바뀔 수 있다
      queryClient.invalidateQueries({ queryKey: transactionsQueryKey }),
      queryClient.invalidateQueries({ queryKey: accountsQueryKey }),
    ])
  }

  async function handleSubmit(input: FixedExpenseInput) {
    if (editing) await updateFixedExpense(editing.id, input)
    else await addFixedExpense(input)
    setIsFormOpen(false)
    await refresh()
  }

  async function handleDelete() {
    if (editing === null) return
    await deleteFixedExpense(editing.id)
    setIsFormOpen(false)
    await refresh()
  }

  // 데이터가 아직 없을 때만 오류 화면을 보여준다. 이미 목록이 있는데 다시 불러오기만 실패한 경우에는
  // 지금 화면을 그대로 둔다 (오류 화면으로 바꾸면 열려 있던 입력 창이 사라져 적던 내용을 잃는다)
  if (listQuery.data === undefined && listQuery.error) {
    return (
      <p role="alert" className="text-destructive">
        {listQuery.error.message}
      </p>
    )
  }
  if (listQuery.data === undefined) return <p className="text-muted-foreground">불러오는 중...</p>

  const { monthlyTotal, items } = listQuery.data
  const activeCount = items.filter((item) => item.isActive).length

  return (
    <div className="flex flex-col gap-6">
      {/* 대표 카드: 자산·저금 화면과 같은 모양 */}
      <Card className="bg-primary text-primary-foreground ring-0 dark:bg-primary/20 dark:text-foreground dark:ring-1 dark:ring-primary/30">
        <CardHeader>
          <CardDescription className="flex items-center gap-1.5 font-medium text-primary-foreground dark:text-foreground">
            <Repeat className="size-4" aria-hidden="true" />
            한 달 고정 지출
          </CardDescription>
          <CardTitle className="text-3xl font-bold tracking-tight [overflow-wrap:anywhere] sm:text-4xl">
            <MoneyText amount={monthlyTotal} />
          </CardTitle>
        </CardHeader>
        <CardContent className="text-sm break-keep">
          진행 중 {activeCount}건 · 결제일이 되면 1시간 안에 가계부에 자동으로 기록합니다.
        </CardContent>
      </Card>

      {items.length === 0 ? (
        <Card className="items-center gap-3 px-4 py-10 text-center text-sm break-keep text-muted-foreground">
          <CalendarClock className="size-8 text-muted-foreground/60" aria-hidden="true" />
          등록된 고정 지출이 없습니다. 통신비나 구독료를 등록해 보세요.
          <Button variant="outline" onClick={() => openForm(null)}>
            <Plus />
            고정 지출 등록
          </Button>
        </Card>
      ) : (
        <Card className="gap-0 py-0">
          <CardHeader className="flex items-center justify-between gap-4 border-b bg-primary/10 py-3">
            <CardTitle className="text-base font-semibold">
              목록 <span className="text-primary">{items.length}</span>
            </CardTitle>
            <Button onClick={() => openForm(null)}>
              <Plus />
              고정 지출 등록
            </Button>
          </CardHeader>
          <ul className="divide-y">
            {items.map((item) => (
              <li key={item.id}>
                <FixedExpenseRow item={item} onSelect={() => openForm(item)} />
              </li>
            ))}
          </ul>
        </Card>
      )}

      <FixedExpenseFormDialog
        key={formKey}
        open={isFormOpen}
        onOpenChange={setIsFormOpen}
        fixedExpense={editing}
        categories={categories}
        accounts={accounts}
        onSubmit={handleSubmit}
        onDelete={handleDelete}
      />
    </div>
  )
}

// 고정 지출 한 줄. 줄 전체가 버튼이라 어디를 눌러도 수정 창이 열린다 (AccountListCard와 같은 모양)
function FixedExpenseRow({ item, onSelect }: { item: FixedExpense; onSelect: () => void }) {
  // 일시정지는 색만이 아니라 아이콘 모양과 글자로도 알려준다 (색각 이상 배려)
  const Icon = item.isActive ? Repeat : Pause

  return (
    <button
      type="button"
      onClick={onSelect}
      className="flex w-full cursor-pointer items-center gap-3 px-4 py-3.5 text-left transition-colors hover:bg-primary/5 focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none focus-visible:ring-inset"
    >
      <span
        aria-hidden="true"
        className={cn(
          'flex size-11 shrink-0 items-center justify-center rounded-xl',
          item.isActive ? TONE_CLASSES.primary : 'bg-muted text-muted-foreground',
        )}
      >
        <Icon className="size-5" />
      </span>
      {/* 모바일: 이름 아래에 금액 / sm 이상: 오른쪽 끝에 금액 */}
      <span className="flex min-w-0 flex-1 flex-col gap-1 sm:flex-row sm:items-center sm:justify-between sm:gap-4">
        <span className="flex min-w-0 flex-col">
          <span className="truncate font-semibold">{item.name}</span>
          <span className="text-sm break-keep text-muted-foreground">
            {item.nextDate ? `매월 ${item.paymentDay}일 · 다음 결제 ${formatDate(item.nextDate)}` : `매월 ${item.paymentDay}일 · 일시정지`}
          </span>
          {/* filter(Boolean): 없는 값(undefined, false)은 빼고 이어 붙인다 (TransactionRow 설명 참고) */}
          <span className="truncate text-sm text-muted-foreground">
            {[item.categoryName, item.accountName, item.moveToBusinessDay && '휴일이면 다음 영업일'].filter(Boolean).join(' · ')}
          </span>
        </span>
        <MoneyText
          amount={item.amount}
          className={cn(
            'text-lg font-bold tracking-tight [overflow-wrap:anywhere] sm:shrink-0',
            !item.isActive && 'text-muted-foreground',
          )}
        />
      </span>
      <ChevronRight aria-hidden="true" className="size-5 shrink-0 text-muted-foreground" />
    </button>
  )
}

export default FixedExpenseTab
