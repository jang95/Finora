import { useState, type FormEvent } from 'react'
import AccountSelect from '@/components/common/AccountSelect'
import AmountInput from '@/components/common/AmountInput'
import DateInput from '@/components/common/DateInput'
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
import type { Account } from '@/types/asset'
import { ENTRY_TYPE_LABELS, type SavingEntry, type SavingEntryInput, type SavingKind } from '@/types/saving'
import { formatFullDate } from '@/utils/format'
import { getToday } from '@/utils/yearMonth'

// 이 폼에서 고를 수 있는 기록 종류 (기존 금액 Opening은 저금 등록·수정에서만)
type EntryType = SavingEntryInput['type']

interface SavingEntryFormDialogProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  // 저금 종류: 출금은 자유저금만 (적금·예금은 만기 수령·중도해지로 뺀다, 결정 D24)
  savingKind: SavingKind
  // 수정할 기록. null이면 새로 추가한다 (TransactionFormDialog와 같은 방식)
  entry: SavingEntry | null
  // 내 계좌 목록 (사용 안 함 포함). 입금·출금에 연결할 계좌를 고른다 (결정 D35)
  accounts: Account[]
  onSubmit: (input: SavingEntryInput) => Promise<void>
  onDelete: () => Promise<void>
}

// 저금 기록(입금·출금·이자) 추가·수정 팝업
function SavingEntryFormDialog({ open, onOpenChange, ...formProps }: SavingEntryFormDialogProps) {
  const isEdit = formProps.entry !== null
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{isEdit ? '기록 수정' : '기록 추가'}</DialogTitle>
          {/* 출금은 자유저금만 된다 (적금·예금·청약은 만기 수령·해지로만 꺼낸다) */}
          <DialogDescription>
            {formProps.savingKind === 'Free' ? '저금에 넣거나 뺀 돈, 받은 이자를 기록하세요.' : '저금에 넣은 돈, 받은 이자를 기록하세요.'}
          </DialogDescription>
        </DialogHeader>
        <SavingEntryForm {...formProps} onCancel={() => onOpenChange(false)} />
      </DialogContent>
    </Dialog>
  )
}

interface SavingEntryFormProps {
  savingKind: SavingKind
  entry: SavingEntry | null
  accounts: Account[]
  onSubmit: (input: SavingEntryInput) => Promise<void>
  onDelete: () => Promise<void>
  onCancel: () => void
}

function SavingEntryForm({ savingKind, entry, accounts, onSubmit, onDelete, onCancel }: SavingEntryFormProps) {
  // 수정이면 그 기록의 종류로 시작한다. Opening은 목록에서 수정 버튼을 주지 않으므로 여기 오지 않는다 → as로 좁힌다
  const [type, setType] = useState<EntryType>((entry?.type as EntryType | undefined) ?? 'Deposit')
  const [date, setDate] = useState(() => entry?.date ?? getToday())
  const [amount, setAmount] = useState(entry?.amount.toString() ?? '')
  const [memo, setMemo] = useState(entry?.memo ?? '')
  // 연결할 계좌 id (문자열, ''는 선택 안 함 — TransactionFormDialog의 accountId 설명 참고)
  const [accountId, setAccountId] = useState(entry?.accountId?.toString() ?? '')
  // 이자를 가계부 수입으로도 기록할지. 새 기록은 켬(결정 D24), 수정이면 지금 연결돼 있는지로 시작한다
  const [recordAsIncome, setRecordAsIncome] = useState(entry === null || entry.transactionId !== undefined)
  const [isSaving, setIsSaving] = useState(false)
  const [error, setError] = useState('')

  const isEdit = entry !== null
  // 종류 버튼: 자유저금만 출금이 있다. 청약은 이자를 해지할 때 한꺼번에 받아서 입금만 (결정 D33)
  const typeOptions: EntryType[] =
    savingKind === 'Free'
      ? ['Deposit', 'Withdrawal', 'Interest']
      : savingKind === 'Housing'
        ? ['Deposit']
        : ['Deposit', 'Interest']

  // 계좌는 입금·출금에만 연결한다. 이자는 저금 안에 쌓이는 돈이라 계좌와 무관하다 (결정 D35)
  const canLinkAccount = type !== 'Interest'
  // 고를 수 있는 계좌: 사용 중 + 이 기록에 이미 연결된 계좌 (거래 입력 창과 같은 규칙)
  const accountOptions = accounts.filter((a) => a.isActive || a.id === entry?.accountId)
  const selectedAccount = accounts.find((a) => a.id.toString() === accountId)
  // 'YYYY-MM-DD' 문자열 비교 = 날짜 비교 (TransactionFormDialog 설명 참고)
  const isBeforeOpening = selectedAccount !== undefined && date !== '' && date < selectedAccount.openingDate

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setError('')
    setIsSaving(true)
    try {
      await onSubmit({
        date,
        type,
        amount: Number(amount),
        memo: memo.trim() || undefined,
        // 이자가 아니면 보내지 않는다 (Backend도 이자일 때만 쓴다)
        recordAsIncome: type === 'Interest' ? recordAsIncome : undefined,
        // 입금·출금이고 계좌를 골랐을 때만 보낸다. Number('')는 0이라 ''를 먼저 걸러낸다
        accountId: canLinkAccount && accountId !== '' ? Number(accountId) : undefined,
      })
    } catch (err) {
      setError(err instanceof Error ? err.message : '저장하지 못했습니다.')
    } finally {
      setIsSaving(false)
    }
  }

  async function handleDelete() {
    setError('')
    setIsSaving(true)
    try {
      await onDelete()
    } catch (err) {
      setError(err instanceof Error ? err.message : '삭제하지 못했습니다.')
    } finally {
      setIsSaving(false)
    }
  }

  return (
    <form onSubmit={handleSubmit} className="flex flex-col gap-4">
      {/* 수정할 때는 종류를 바꿀 수 없다 (Backend 규칙: 지우고 다시 입력). 버튼을 꺼 둔다 */}
      <div className={typeOptions.length === 3 ? 'grid grid-cols-3 gap-2' : 'grid grid-cols-2 gap-2'}>
        {typeOptions.map((option) => (
          <Button
            key={option}
            type="button"
            variant={type === option ? 'default' : 'outline'}
            aria-pressed={type === option}
            disabled={isEdit && type !== option}
            onClick={() => setType(option)}
          >
            {ENTRY_TYPE_LABELS[option]}
          </Button>
        ))}
      </div>

      <div className="flex flex-col gap-2">
        <Label htmlFor="entryDate">날짜</Label>
        <DateInput id="entryDate" required value={date} onChange={(event) => setDate(event.target.value)} />
      </div>

      <div className="flex flex-col gap-2">
        <Label htmlFor="entryAmount">{type === 'Interest' ? '받은 이자 (세후)' : '금액'}</Label>
        <AmountInput id="entryAmount" required value={amount} onChange={setAmount} />
      </div>

      {type === 'Interest' && (
        <div className="flex items-start gap-2">
          {/* Checkbox(Radix)는 onChange 대신 onCheckedChange로 값을 알려준다.
              값이 true / false / 'indeterminate'(반쯤 선택) 셋 중 하나라서 === true로 boolean을 만든다 */}
          <Checkbox
            id="recordAsIncome"
            checked={recordAsIncome}
            onCheckedChange={(checked) => setRecordAsIncome(checked === true)}
          />
          <div className="flex flex-col gap-1">
            <Label htmlFor="recordAsIncome">가계부 수입으로도 기록</Label>
            {/* 이자는 새로 생긴 돈이라 수입으로 센다. 입금·출금은 이미 가진 돈을 옮기는 것이라 수입·지출이 아니다 (결정 D24) */}
            <p className="text-xs text-muted-foreground">"이자" 카테고리로 같은 날짜에 기록되고, 이 기록과 함께 수정·삭제됩니다.</p>
          </div>
        </div>
      )}

      {/* 등록한 계좌가 없으면 칸을 숨긴다 (거래 입력 창과 같다) */}
      {canLinkAccount && accountOptions.length > 0 && (
        <div className="flex flex-col gap-2">
          {/* 입금 = 계좌에서 돈을 꺼내 저금에 넣음 → "출금 계좌" / 출금 = 저금에서 꺼내 계좌로 받음 → "입금 계좌" */}
          <Label htmlFor="entryAccount">{type === 'Deposit' ? '출금 계좌' : '입금 계좌'}</Label>
          <AccountSelect
            id="entryAccount"
            accounts={accountOptions}
            aria-describedby="entryAccountHelp"
            value={accountId}
            onChange={setAccountId}
          />
          <p id="entryAccountHelp" className="text-xs break-keep text-muted-foreground">
            {isBeforeOpening
              ? `이 계좌의 기준일(${formatFullDate(selectedAccount.openingDate)})보다 앞선 기록이라 잔액은 바뀌지 않습니다.`
              : type === 'Deposit'
                ? '고르면 이 계좌 잔액에서 빠집니다. 가계부 지출로는 잡히지 않습니다.'
                : '고르면 이 계좌 잔액에 더해집니다. 가계부 수입으로는 잡히지 않습니다.'}
          </p>
        </div>
      )}

      <div className="flex flex-col gap-2">
        <Label htmlFor="entryMemo">메모</Label>
        <Input
          id="entryMemo"
          autoComplete="off"
          maxLength={100}
          placeholder="선택 입력"
          value={memo}
          onChange={(event) => setMemo(event.target.value)}
        />
      </div>

      {error && (
        <p role="alert" className="text-sm text-destructive">
          {error}
        </p>
      )}

      <DialogFooter>
        {isEdit && (
          <AlertDialog>
            <AlertDialogTrigger asChild>
              <Button type="button" variant="destructive" className="sm:mr-auto" disabled={isSaving}>
                삭제
              </Button>
            </AlertDialogTrigger>
            <AlertDialogContent>
              <AlertDialogHeader>
                <AlertDialogTitle>이 기록을 삭제할까요?</AlertDialogTitle>
                <AlertDialogDescription className="break-keep">
                  {entry.transactionId !== undefined
                    ? '연결된 가계부 이자 수입도 함께 삭제됩니다. 되돌릴 수 없습니다.'
                    : '삭제한 기록은 되돌릴 수 없습니다.'}
                  {/* 계좌에 연결한 입금·출금이면 그 계좌 잔액도 바뀐다 (결정 D35) */}
                  {entry.accountId !== undefined && ' 이 기록은 계좌에 연결되어 있어 삭제하면 그 계좌 잔액도 바뀝니다.'}
                </AlertDialogDescription>
              </AlertDialogHeader>
              <AlertDialogFooter>
                <AlertDialogCancel>취소</AlertDialogCancel>
                <AlertDialogAction variant="destructive" onClick={handleDelete}>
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

export default SavingEntryFormDialog
