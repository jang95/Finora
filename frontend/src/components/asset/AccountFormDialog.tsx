import { useState, type FormEvent } from 'react'
import { ACCOUNT_TYPE_STYLES } from '@/components/asset/accountTypeStyles'
import AmountInput from '@/components/common/AmountInput'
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
import { ACCOUNT_TYPE_LABELS, type Account, type AccountInput, type AccountType } from '@/types/asset'
import { getToday } from '@/utils/yearMonth'

const TYPE_OPTIONS: AccountType[] = ['Bank', 'Cash', 'Brokerage', 'Other']

interface AccountFormProps {
  account: Account | null // 수정할 계좌. null이면 새로 등록
  onSubmit: (input: AccountInput) => Promise<void>
  onDelete: () => Promise<void>
}

interface AccountFormDialogProps extends AccountFormProps {
  open: boolean
  onOpenChange: (open: boolean) => void
}

// 계좌 등록·수정 팝업. 구조(바깥 Dialog + 안쪽 폼)는 TransactionFormDialog 설명 참고
function AccountFormDialog({ open, onOpenChange, ...formProps }: AccountFormDialogProps) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{formProps.account ? '계좌 수정' : '계좌 등록'}</DialogTitle>
          <DialogDescription>통장이나 현금을 등록하세요. 예금·적금은 저금 메뉴에서 관리합니다.</DialogDescription>
        </DialogHeader>
        <AccountForm {...formProps} onCancel={() => onOpenChange(false)} />
      </DialogContent>
    </Dialog>
  )
}

function AccountForm({ account, onSubmit, onDelete, onCancel }: AccountFormProps & { onCancel: () => void }) {
  const [name, setName] = useState(account?.name ?? '')
  const [type, setType] = useState<AccountType>(account?.type ?? 'Bank')
  // 금액 칸은 숫자만 받으므로 "크기"와 "마이너스인지"를 나눠서 들고 있다가 저장할 때 합친다
  const [amount, setAmount] = useState(account ? Math.abs(account.openingBalance).toString() : '')
  const [isNegative, setIsNegative] = useState(account !== null && account.openingBalance < 0)
  const [openingDate, setOpeningDate] = useState(() => account?.openingDate ?? getToday())
  const [isActive, setIsActive] = useState(account?.isActive ?? true)
  const [isSaving, setIsSaving] = useState(false)
  const [error, setError] = useState('')

  // 저장과 삭제는 "버튼 끄기 → 실행 → 실패하면 문구 → 버튼 켜기" 순서가 같아서 함수 하나로 묶었다.
  // 매개변수로 "할 일"(함수)을 받는다. C#의 Func<Task>와 같다.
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
    const size = Number(amount)
    void run(
      () =>
        onSubmit({
          name: name.trim(),
          type,
          // 0에 -를 붙이면 자바스크립트에서는 -0이라는 값이 된다. 0일 때는 그대로 0을 보낸다
          openingBalance: isNegative && size !== 0 ? -size : size,
          openingDate,
          isActive,
        }),
      '저장하지 못했습니다.',
    )
  }

  return (
    <form onSubmit={handleSubmit} className="flex flex-col gap-4">
      {/* 종류 선택. role="group" + aria-label: 화면낭독기에 "계좌 종류" 묶음이라고 알린다 */}
      <div role="group" aria-label="계좌 종류" className="grid grid-cols-4 gap-2">
        {TYPE_OPTIONS.map((option) => {
          const Icon = ACCOUNT_TYPE_STYLES[option].icon
          return (
            <Button
              key={option}
              type="button"
              variant={type === option ? 'default' : 'outline'}
              aria-pressed={type === option}
              onClick={() => setType(option)}
            >
              <Icon aria-hidden="true" />
              {ACCOUNT_TYPE_LABELS[option]}
            </Button>
          )
        })}
      </div>

      <div className="flex flex-col gap-2">
        <Label htmlFor="accountName">이름</Label>
        <Input
          id="accountName"
          autoComplete="off"
          maxLength={50}
          placeholder="예: 생활비 통장"
          required
          value={name}
          onChange={(event) => setName(event.target.value)}
        />
      </div>

      <div className="flex flex-col gap-2">
        <Label htmlFor="openingDate">기준일</Label>
        <Input
          id="openingDate"
          type="date"
          required
          max={getToday()}
          value={openingDate}
          onChange={(event) => setOpeningDate(event.target.value)}
        />
      </div>

      <div className="flex flex-col gap-2">
        <Label htmlFor="openingBalance">기준 금액</Label>
        {/* pattern을 바꿔서 0원도 받는다 (AmountInput 기본값은 1 이상). 새로 만든 통장은 0원일 수 있다 */}
        <AmountInput
          id="openingBalance"
          pattern="[0-9,]+"
          required
          aria-describedby="openingBalanceHelp"
          value={amount}
          onChange={setAmount}
        />
        <p id="openingBalanceHelp" className="text-sm text-muted-foreground">
          기준일이 시작될 때 계좌에 있던 돈입니다. 기준일 전의 거래는 이 금액에 이미 들어 있는 것으로 봅니다.
        </p>
        <div className="flex items-center gap-2 py-1">
          <Checkbox
            id="isNegative"
            checked={isNegative}
            onCheckedChange={(checked) => setIsNegative(checked === true)}
          />
          <Label htmlFor="isNegative">마이너스 금액 (마이너스 통장)</Label>
        </div>
      </div>

      {/* 새로 등록하는 계좌는 항상 사용 중이라 수정할 때만 보여준다 */}
      {account !== null && (
        <div className="flex flex-col gap-1">
          <div className="flex items-center gap-2 py-1">
            <Checkbox
              id="isInactive"
              aria-describedby="isInactiveHelp"
              checked={!isActive}
              onCheckedChange={(checked) => setIsActive(checked !== true)}
            />
            <Label htmlFor="isInactive">더 이상 사용하지 않는 계좌</Label>
          </div>
          <p id="isInactiveHelp" className="text-sm text-muted-foreground">
            목록 아래로 옮깁니다. 남은 돈은 총자산에 계속 포함됩니다.
          </p>
        </div>
      )}

      {error && (
        <p role="alert" className="text-sm text-destructive">
          {error}
        </p>
      )}

      <DialogFooter>
        {account !== null && (
          <AlertDialog>
            <AlertDialogTrigger asChild>
              <Button type="button" variant="destructive" className="sm:mr-auto" disabled={isSaving}>
                삭제
              </Button>
            </AlertDialogTrigger>
            <AlertDialogContent>
              <AlertDialogHeader>
                <AlertDialogTitle>{account.name} 계좌를 삭제할까요?</AlertDialogTitle>
                <AlertDialogDescription>
                  삭제한 계좌는 되돌릴 수 없습니다. 기록을 남기려면 삭제하지 말고 "더 이상 사용하지 않는 계좌"로 바꾸세요.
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

export default AccountFormDialog
