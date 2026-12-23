import { useState, type FormEvent } from 'react'
import AccountSelect from '@/components/common/AccountSelect'
import AmountInput from '@/components/common/AmountInput'
import MoneyText from '@/components/common/MoneyText'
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
import type { CloseSavingInput, Saving } from '@/types/saving'
import { getToday } from '@/utils/yearMonth'

type CloseType = CloseSavingInput['type']

interface CloseSavingDialogProps {
  // 열린 종류(만기 수령 / 중도해지). null이면 닫힘 — 열림 여부와 종류를 state 하나로 함께 쥔다
  closeType: CloseType | null
  onClose: () => void
  saving: Saving
  // 내 계좌 목록. 받은 돈이 들어간 계좌를 고른다 (선택, 결정 D35)
  accounts: Account[]
  onSubmit: (input: CloseSavingInput) => Promise<void>
}

// 적금·예금 만기 수령 / 중도해지 팝업 (결정 D24).
// 받은 이자를 적으면 이자 기록(+ 가계부 수입)을 남기고, 현재 금액 + 이자 전부를 출금으로 기록한 뒤 완료로 바꾼다.
function CloseSavingDialog({ closeType, onClose, saving, accounts, onSubmit }: CloseSavingDialogProps) {
  return (
    // !== null: closeType이 있으면 열림. 닫기(바깥 클릭·Esc)를 누르면 onOpenChange(false) → onClose
    <Dialog open={closeType !== null} onOpenChange={(open) => !open && onClose()}>
      <DialogContent>
        {closeType !== null && (
          <>
            <DialogHeader>
              {/* 청약은 만기가 없어서 "해지" 하나뿐이다 (결정 D33) */}
              <DialogTitle>
                {saving.kind === 'Housing' ? '해지' : closeType === 'Maturity' ? '만기 수령' : '중도해지'}
              </DialogTitle>
              <DialogDescription>
                현재 금액 <MoneyText amount={saving.balance} />과 받은 이자를 모두 꺼낸 것으로 기록하고, 저금을 완료로
                바꿉니다.
              </DialogDescription>
            </DialogHeader>
            <CloseSavingForm closeType={closeType} saving={saving} accounts={accounts} onSubmit={onSubmit} onCancel={onClose} />
          </>
        )}
      </DialogContent>
    </Dialog>
  )
}

interface CloseSavingFormProps {
  closeType: CloseType
  saving: Saving
  accounts: Account[]
  onSubmit: (input: CloseSavingInput) => Promise<void>
  onCancel: () => void
}

function CloseSavingForm({ closeType, saving, accounts, onSubmit, onCancel }: CloseSavingFormProps) {
  const today = getToday()
  // 날짜 처음 값: 만기 수령이고 만기일이 이미 지났으면 만기일, 아니면 오늘.
  // 'YYYY-MM-DD' 문자열은 글자 순서 = 날짜 순서라서 <=로 바로 비교할 수 있다
  const [date, setDate] = useState(() =>
    closeType === 'Maturity' && saving.maturityDate && saving.maturityDate <= today ? saving.maturityDate : today,
  )
  const [interest, setInterest] = useState('')
  const [recordAsIncome, setRecordAsIncome] = useState(true)
  // 받은 돈이 들어간 계좌 ('' = 선택 안 함). 새로 고르는 것이라 사용 중인 계좌만 보여준다
  const [accountId, setAccountId] = useState('')
  const accountOptions = accounts.filter((a) => a.isActive)
  const [isSaving, setIsSaving] = useState(false)
  const [error, setError] = useState('')

  // 만기 수령이면 예상 이자(세후)를 참고로 보여준다. 중도해지는 은행마다 중도해지 이율이 달라 예상할 수 없다.
  // 청약은 중도해지 이율이 따로 없고, Backend가 "오늘 해지하면" 기준으로 계산해 두었다 (HousingRates)
  const calc = saving.calculation
  const showExpected = closeType === 'Maturity' || saving.kind === 'Housing'
  const expectedAfterTax =
    showExpected && calc.expectedInterest !== undefined && calc.expectedTax !== undefined
      ? { interest: calc.expectedInterest, tax: calc.expectedTax }
      : null

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setError('')
    setIsSaving(true)
    try {
      await onSubmit({
        type: closeType,
        date,
        interest: interest === '' ? undefined : Number(interest),
        recordInterestAsIncome: recordAsIncome,
        accountId: accountId === '' ? undefined : Number(accountId),
      })
    } catch (err) {
      setError(err instanceof Error ? err.message : '처리하지 못했습니다.')
    } finally {
      setIsSaving(false)
    }
  }

  return (
    <form onSubmit={handleSubmit} className="flex flex-col gap-4">
      <div className="flex flex-col gap-2">
        <Label htmlFor="closeDate">{closeType === 'Maturity' ? '수령일' : '해지일'}</Label>
        <Input
          id="closeDate"
          type="date"
          required
          min={saving.startDate}
          value={date}
          onChange={(event) => setDate(event.target.value)}
        />
      </div>

      <div className="flex flex-col gap-2">
        <Label htmlFor="closeInterest">받은 이자 (세후, 선택)</Label>
        {/* AmountInput은 1 이상만 허용한다. 이자가 없으면 비워 둔다 */}
        <AmountInput id="closeInterest" value={interest} onChange={setInterest} />
        {expectedAfterTax && (
          <p className="text-xs text-muted-foreground">
            {/* 예상 값은 Backend가 오늘 날짜로 계산한 것이라, 해지일을 바꿔도 그대로다 */}
            오늘 기준 예상 이자 <MoneyText amount={expectedAfterTax.interest} /> − 세금{' '}
            <MoneyText amount={expectedAfterTax.tax} />. 통장에 실제로 들어온 이자를 적으세요.
          </p>
        )}
      </div>

      {/* 이자를 적었을 때만 의미가 있다 */}
      {interest !== '' && (
        <div className="flex items-start gap-2">
          <Checkbox
            id="closeRecordAsIncome"
            checked={recordAsIncome}
            onCheckedChange={(checked) => setRecordAsIncome(checked === true)}
          />
          {/* Checkbox 설명은 SavingEntryFormDialog 참고 */}
          <Label htmlFor="closeRecordAsIncome">이자를 가계부 수입으로도 기록</Label>
        </div>
      )}

      {/* 계좌가 없으면 칸을 숨긴다 (SavingEntryFormDialog와 같다) */}
      {accountOptions.length > 0 && (
        <div className="flex flex-col gap-2">
          <Label htmlFor="closeAccount">입금 계좌</Label>
          <AccountSelect
            id="closeAccount"
            accounts={accountOptions}
            aria-describedby="closeAccountHelp"
            value={accountId}
            onChange={setAccountId}
          />
          <p id="closeAccountHelp" className="text-xs break-keep text-muted-foreground">
            고르면 꺼낸 돈(현재 금액 + 이자)이 이 계좌 잔액에 더해집니다.
          </p>
          {/* 이자를 가계부 수입으로도 적고 입금 계좌도 고르면, 이자는 이미 계좌로 들어온 돈이다.
              사용자가 같은 이자를 "계좌에 연결한 수입"으로 또 적으면 계좌 잔액에 두 번 더해지므로 미리 알린다 */}
          {recordAsIncome && interest !== '' && accountId !== '' && (
            <p className="text-xs break-keep text-muted-foreground">
              입금 계좌에는 이자까지 포함한 금액이 들어갑니다. 같은 이자를 계좌에 연결한 수입으로 따로 또 적지 마세요.
            </p>
          )}
        </div>
      )}

      {error && (
        <p role="alert" className="text-sm text-destructive">
          {error}
        </p>
      )}

      <DialogFooter>
        <Button type="button" variant="outline" onClick={onCancel}>
          취소
        </Button>
        <Button type="submit" disabled={isSaving}>
          {isSaving
            ? '처리 중...'
            : saving.kind === 'Housing'
              ? '해지'
              : closeType === 'Maturity'
                ? '만기 수령'
                : '중도해지'}
        </Button>
      </DialogFooter>
    </form>
  )
}

export default CloseSavingDialog
