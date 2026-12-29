import { useState, type FormEvent } from 'react'
import AccountSelect from '@/components/common/AccountSelect'
import AmountInput from '@/components/common/AmountInput'
import CategorySelect from '@/components/common/CategorySelect'
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from '@/components/ui/alert-dialog'
import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { NativeSelect, NativeSelectOption } from '@/components/ui/native-select'
import type { Account } from '@/types/asset'
import type { Category } from '@/types/category'
import type { FixedExpense, FixedExpenseInput } from '@/types/fixedExpense'
import { addMonths, getThisMonth, getToday, toDateKey } from '@/utils/yearMonth'

// 1 ~ 31. Array.from({ length: 31 }, (_, i) => i + 1): 길이 31인 배열을 만들고 각 자리에 순번+1을 넣는다
const PAYMENT_DAYS = Array.from({ length: 31 }, (_, index) => index + 1)

interface FixedExpenseFormProps {
  fixedExpense: FixedExpense | null // 수정할 항목. null이면 새로 등록
  categories: Category[]
  accounts: Account[]
  onSubmit: (input: FixedExpenseInput) => Promise<void>
  onDelete: () => Promise<void>
}

interface FixedExpenseFormDialogProps extends FixedExpenseFormProps {
  open: boolean
  onOpenChange: (open: boolean) => void
}

// 고정 지출 등록·수정 팝업 (결정 D40). 구조(바깥 Dialog + 안쪽 폼)는 TransactionFormDialog 설명 참고
function FixedExpenseFormDialog({ open, onOpenChange, ...formProps }: FixedExpenseFormDialogProps) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      {/* 칸이 많아 작은 휴대폰에서는 화면보다 길어진다. 창 안에서 스크롤되게 한다 (SavingFormDialog와 같다) */}
      <DialogContent className="max-h-[90svh] overflow-y-auto">
        <DialogHeader>
          <DialogTitle>{formProps.fixedExpense ? '고정 지출 수정' : '고정 지출 등록'}</DialogTitle>
          <DialogDescription>
            {formProps.fixedExpense
              ? '바꾼 내용은 다음 결제부터 적용됩니다. 이미 기록된 거래는 그대로입니다.'
              : '매달 결제일에 가계부 지출로 자동 기록합니다.'}
          </DialogDescription>
        </DialogHeader>
        <FixedExpenseForm {...formProps} onCancel={() => onOpenChange(false)} />
      </DialogContent>
    </Dialog>
  )
}

function FixedExpenseForm({
  fixedExpense,
  categories,
  accounts,
  onSubmit,
  onDelete,
  onCancel,
}: FixedExpenseFormProps & { onCancel: () => void }) {
  const [name, setName] = useState(fixedExpense?.name ?? '')
  const [amount, setAmount] = useState(fixedExpense?.amount.toString() ?? '')
  // select의 값은 항상 문자열이라 문자열로 들고 있다가 저장할 때 숫자로 바꾼다. ''는 "선택 안 함"
  const [paymentDay, setPaymentDay] = useState(fixedExpense?.paymentDay.toString() ?? '')
  const [categoryId, setCategoryId] = useState(fixedExpense?.categoryId.toString() ?? '')
  const [accountId, setAccountId] = useState(fixedExpense?.accountId?.toString() ?? '')
  const [moveToBusinessDay, setMoveToBusinessDay] = useState(fixedExpense?.moveToBusinessDay ?? false)
  // 시작하는 달 (등록할 때만, 결정 D42). ''는 "아직 직접 고르지 않음" → 결제일에 맞춰 아래에서 기본값을 정한다
  const [chosenStartMonth, setChosenStartMonth] = useState('')
  const [isActive, setIsActive] = useState(fixedExpense?.isActive ?? true)
  const [isSaving, setIsSaving] = useState(false)
  const [error, setError] = useState('')

  // 이번 달부터 12개월. 값은 그달 1일('2026-12-01')
  const thisMonth = getThisMonth()
  const startMonths = Array.from({ length: 12 }, (_, index) => addMonths(thisMonth, index))
  // 이번 달 결제일이 지났으면 기본값은 다음 달: 이미 가계부에 직접 적은 지출과 겹치지 않게 한다.
  // [파생 값] 다른 state로 계산할 수 있는 값은 state로 만들지 않는다. 결제일을 바꾸면 기본값도 저절로 따라간다
  const isPassed = paymentDay !== '' && Number(paymentDay) < Number(getToday().slice(8))
  const startMonth = chosenStartMonth || toDateKey(startMonths[isPassed ? 1 : 0], 1)
  const startsThisMonth = startMonth === toDateKey(thisMonth, 1)

  // 사용 중인 계좌 + 이미 연결된 계좌 (TransactionFormDialog 설명 참고)
  const accountOptions = accounts.filter((a) => a.isActive || a.id === fixedExpense?.accountId)

  // 저장·삭제 공통: 버튼 끄기 → 실행 → 실패하면 문구 → 버튼 켜기 (AccountFormDialog의 run 설명 참고)
  async function run(action: () => Promise<void>, failMessage: string) {
    setError('')
    setIsSaving(true)
    try {
      await action()
    } catch (err) {
      setError(err instanceof Error ? err.message : failMessage)
    } finally {
      setIsSaving(false)
    }
  }

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    void run(
      () =>
        onSubmit({
          name: name.trim(),
          amount: Number(amount),
          paymentDay: Number(paymentDay),
          categoryId: Number(categoryId),
          accountId: accountId === '' ? undefined : Number(accountId),
          moveToBusinessDay,
          isActive,
          startMonth: fixedExpense === null ? startMonth : undefined,
        }),
      '저장하지 못했습니다.',
    )
  }

  return (
    <form onSubmit={handleSubmit} className="flex flex-col gap-4">
      <div className="flex flex-col gap-2">
        <Label htmlFor="fixedName">이름</Label>
        <Input
          id="fixedName"
          autoComplete="off"
          maxLength={50}
          placeholder="예: 넷플릭스, 휴대폰 요금"
          required
          value={name}
          onChange={(event) => setName(event.target.value)}
        />
      </div>

      <div className="flex flex-col gap-2">
        <Label htmlFor="fixedAmount">매달 금액</Label>
        <AmountInput id="fixedAmount" required value={amount} onChange={setAmount} />
      </div>

      <div className="flex flex-col gap-2">
        <Label htmlFor="paymentDay">결제일</Label>
        <NativeSelect
          id="paymentDay"
          className="w-full"
          required
          aria-describedby="paymentDayHelp"
          value={paymentDay}
          onChange={(event) => setPaymentDay(event.target.value)}
        >
          <NativeSelectOption value="">선택하세요</NativeSelectOption>
          {PAYMENT_DAYS.map((day) => (
            <NativeSelectOption key={day} value={day}>
              매월 {day}일
            </NativeSelectOption>
          ))}
        </NativeSelect>
        {Number(paymentDay) > 28 && (
          <p id="paymentDayHelp" className="text-sm break-keep text-muted-foreground">
            {paymentDay}일이 없는 달에는 그달 마지막 날에 기록합니다.
          </p>
        )}
        <div className="flex items-center gap-2 py-1">
          <Checkbox
            id="moveToBusinessDay"
            aria-describedby="moveToBusinessDayHelp"
            checked={moveToBusinessDay}
            onCheckedChange={(checked) => setMoveToBusinessDay(checked === true)}
          />
          <Label htmlFor="moveToBusinessDay">휴일이면 다음 영업일에 기록</Label>
        </div>
        <p id="moveToBusinessDayHelp" className="text-sm break-keep text-muted-foreground">
          통신비·보험료처럼 자동이체로 나가면 켜세요. 카드로 결제하는 구독은 보통 휴일에도 결제됩니다.
        </p>
      </div>

      {/* 이미 등록한 항목은 시작한 뒤일 수 있어 등록할 때만 고른다 */}
      {fixedExpense === null && (
        <div className="flex flex-col gap-2">
          <Label htmlFor="startMonth">시작하는 달</Label>
          <NativeSelect
            id="startMonth"
            className="w-full"
            aria-describedby="startMonthHelp"
            value={startMonth}
            onChange={(event) => setChosenStartMonth(event.target.value)}
          >
            {startMonths.map((month, index) => (
              <NativeSelectOption key={toDateKey(month, 1)} value={toDateKey(month, 1)}>
                {month.year}년 {month.month}월{index === 0 ? ' (이번 달)' : index === 1 ? ' (다음 달)' : ''}
              </NativeSelectOption>
            ))}
          </NativeSelect>
          <p id="startMonthHelp" className="text-sm break-keep text-muted-foreground">
            {!isPassed
              ? '고른 달의 결제일부터 기록합니다.'
              : startsThisMonth
                ? '이번 달 결제일이 지나서 그 결제도 가계부에 기록합니다. 이미 직접 적었다면 다음 달을 고르세요.'
                : '이번 달 결제일은 지났습니다. 이번 달 지출도 기록하려면 이번 달을 고르세요.'}
          </p>
        </div>
      )}

      <div className="flex flex-col gap-2">
        <Label htmlFor="fixedCategory">카테고리</Label>
        <CategorySelect
          id="fixedCategory"
          categories={categories}
          type="Expense"
          value={categoryId}
          onChange={setCategoryId}
        />
      </div>

      {/* 등록한 계좌가 없으면 칸을 숨긴다 (거래 입력과 같다) */}
      {accountOptions.length > 0 && (
        <div className="flex flex-col gap-2">
          <Label htmlFor="fixedAccount">계좌</Label>
          <AccountSelect id="fixedAccount" accounts={accountOptions} value={accountId} onChange={setAccountId} />
        </div>
      )}

      {/* 새로 등록하는 항목은 항상 진행 중이라 수정할 때만 보여준다 */}
      {fixedExpense !== null && (
        <div className="flex flex-col gap-1">
          <div className="flex items-center gap-2 py-1">
            <Checkbox
              id="isPaused"
              aria-describedby="isPausedHelp"
              checked={!isActive}
              onCheckedChange={(checked) => setIsActive(checked !== true)}
            />
            <Label htmlFor="isPaused">일시정지</Label>
          </div>
          <p id="isPausedHelp" className="text-sm break-keep text-muted-foreground">
            쉬는 동안에는 기록하지 않습니다. 다시 시작하면 그다음 결제일부터 기록합니다.
          </p>
        </div>
      )}

      {error && (
        <p role="alert" className="text-sm text-destructive">
          {error}
        </p>
      )}

      <DialogFooter>
        {fixedExpense !== null && (
          <AlertDialog>
            <AlertDialogTrigger asChild>
              <Button type="button" variant="destructive" className="sm:mr-auto" disabled={isSaving}>
                삭제
              </Button>
            </AlertDialogTrigger>
            <AlertDialogContent>
              <AlertDialogHeader>
                <AlertDialogTitle>{fixedExpense.name} 고정 지출을 삭제할까요?</AlertDialogTitle>
                <AlertDialogDescription>
                  앞으로 자동 기록하지 않습니다. 이미 가계부에 기록된 거래는 남고, "고정" 표시만 사라집니다.
                </AlertDialogDescription>
              </AlertDialogHeader>
              <AlertDialogFooter>
                <AlertDialogCancel>취소</AlertDialogCancel>
                <AlertDialogAction variant="destructive" onClick={() => void run(onDelete, '삭제하지 못했습니다.')}>
                  삭제
                </AlertDialogAction>
              </AlertDialogFooter>
            </AlertDialogContent>
          </AlertDialog>
        )}
        <Button type="button" variant="outline" onClick={onCancel}>
          취소
        </Button>
        <Button type="submit" disabled={isSaving}>
          {isSaving ? '저장 중...' : '저장'}
        </Button>
      </DialogFooter>
    </form>
  )
}

export default FixedExpenseFormDialog
