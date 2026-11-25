import { useState, type FormEvent, type ReactNode } from 'react'
import AmountInput from '@/components/common/AmountInput'
import { Button } from '@/components/ui/button'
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
import {
  PAYMENT_TYPE_LABELS,
  SAVING_KIND_LABELS,
  type InterestMethod,
  type SavingInput,
  type SavingKind,
  type SavingPaymentType,
} from '@/types/saving'
import { getToday } from '@/utils/yearMonth'

// Object.keys는 string[]을 돌려준다. 이름표 객체의 키가 곧 종류 목록이라, 타입을 SavingKind[]로 알려준다 (as 설명은 TransactionsPage 참고)
const KIND_OPTIONS = Object.keys(SAVING_KIND_LABELS) as SavingKind[]
const PAYMENT_TYPE_OPTIONS = Object.keys(PAYMENT_TYPE_LABELS) as SavingPaymentType[]

// 세율 선택지 (결정 D24: 기본 일반과세 15.4%, 비과세 0%). 값은 문자열로 들고 있다가 보낼 때 숫자로 바꾼다
const TAX_OPTIONS = [
  { value: '15.4', label: '일반과세 15.4%' },
  { value: '9.5', label: '세금우대 9.5%' },
  { value: '0', label: '비과세 0%' },
]

interface SavingFormDialogProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  // 저장은 부모(SavingsPage)가 한다. 컴포넌트는 입력값만 넘긴다 (TransactionFormDialog 설명 참고)
  onSubmit: (input: SavingInput) => Promise<void>
}

// 저금 등록 팝업. 수정은 상세 화면을 만들 때 붙인다 (기존 금액은 상세의 기록 목록에 있어서).
function SavingFormDialog({ open, onOpenChange, onSubmit }: SavingFormDialogProps) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      {/* 칸이 많아서 화면보다 길어질 수 있다. max-h + overflow-y-auto로 팝업 안에서 스크롤한다 */}
      <DialogContent className="max-h-[90svh] overflow-y-auto">
        <DialogHeader>
          <DialogTitle>저금 등록</DialogTitle>
          <DialogDescription>자유저금·적금·예금을 등록하세요. 금액·이자는 저장 후 자동으로 계산됩니다.</DialogDescription>
        </DialogHeader>
        {/* 닫히면 폼이 사라져서(unmount) 다시 열면 빈 칸부터 시작한다 (TransactionFormDialog 설명 참고) */}
        <SavingForm onSubmit={onSubmit} onCancel={() => onOpenChange(false)} />
      </DialogContent>
    </Dialog>
  )
}

interface SavingFormProps {
  onSubmit: (input: SavingInput) => Promise<void>
  onCancel: () => void
}

function SavingForm({ onSubmit, onCancel }: SavingFormProps) {
  const [kind, setKind] = useState<SavingKind>('Installment')
  // 새로 가입 / 이미 가입해 진행 중인 상품. 진행 중이면 "기존 금액" 칸이 나온다 (결정 D24)
  const [isExisting, setIsExisting] = useState(false)
  const [name, setName] = useState('')
  const [bankName, setBankName] = useState('')
  const [startDate, setStartDate] = useState(() => getToday())
  const [maturityDate, setMaturityDate] = useState('')
  const [targetAmount, setTargetAmount] = useState('')
  const [paymentType, setPaymentType] = useState<SavingPaymentType>('Fixed')
  const [plannedAmount, setPlannedAmount] = useState('')
  const [interestRate, setInterestRate] = useState('')
  const [interestMethod, setInterestMethod] = useState<InterestMethod>('Simple')
  const [taxRate, setTaxRate] = useState('15.4')
  const [openingAmount, setOpeningAmount] = useState('')
  const [memo, setMemo] = useState('')
  const [isSaving, setIsSaving] = useState(false)
  const [error, setError] = useState('')

  const isFree = kind === 'Free'
  const isInstallment = kind === 'Installment'
  const isDeposit = kind === 'Deposit'
  // 정액·26주형 적금은 계획 금액이 꼭 있어야 일정을 계산할 수 있다. 자유적립·자유저금은 선택
  const isPlannedRequired = isInstallment && paymentType !== 'Flexible'

  // 칸 이름은 종류에 따라 다르다 (같은 PlannedAmount라도 적금은 "월 납입액", 26주형은 "첫 주 금액")
  const plannedBaseLabel = isFree ? '매달 넣을 금액' : paymentType === 'WeeklyIncreasing' ? '첫 주 금액' : '월 납입액'
  // 선택 칸은 이름에 "(선택)"을 붙인다 (목표일·연이율 칸과 같은 표시 방식)
  const plannedLabel = isPlannedRequired ? plannedBaseLabel : `${plannedBaseLabel} (선택)`
  const openingLabel = isDeposit ? '원금' : '지금까지 넣은 금액'

  // 빈 칸은 보내지 않는다 (undefined → JSON에서 빠짐 → Backend에서 null)
  const toNumber = (value: string) => (value === '' ? undefined : Number(value))

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setError('')
    setIsSaving(true)
    try {
      // 지금 종류에서 보이는 칸만 보낸다. 종류를 바꾸기 전에 입력한 값이 섞여 저장되지 않게 한다
      await onSubmit({
        name: name.trim(),
        kind,
        bankName: bankName.trim() || undefined,
        startDate,
        maturityDate: maturityDate || undefined,
        targetAmount: isFree ? toNumber(targetAmount) : undefined,
        paymentType: isInstallment ? paymentType : undefined,
        plannedAmount: isDeposit ? undefined : toNumber(plannedAmount),
        // 연이율 "3.5"(%) → 3.5. 계산은 Backend decimal에서 한다 (결정 D4)
        interestRate: toNumber(interestRate),
        interestMethod,
        taxRate: Number(taxRate),
        memo: memo.trim() || undefined,
        openingAmount: isExisting ? toNumber(openingAmount) : undefined,
      })
    } catch (err) {
      setError(err instanceof Error ? err.message : '저장하지 못했습니다.')
    } finally {
      setIsSaving(false)
    }
  }

  return (
    <form onSubmit={handleSubmit} className="flex flex-col gap-4">
      {/* 종류 선택 (거래 폼의 지출/수입 버튼과 같은 방식) */}
      <div className="grid grid-cols-3 gap-2">
        {KIND_OPTIONS.map((option) => (
          <Button
            key={option}
            type="button"
            variant={kind === option ? 'default' : 'outline'}
            aria-pressed={kind === option}
            onClick={() => setKind(option)}
          >
            {SAVING_KIND_LABELS[option]}
          </Button>
        ))}
      </div>

      <Field id="savingName" label="이름">
        <Input
          id="savingName"
          required
          maxLength={50}
          autoComplete="off"
          placeholder={isFree ? '예: 여행 자금' : '예: ○○은행 정기적금'}
          value={name}
          onChange={(event) => setName(event.target.value)}
        />
      </Field>

      <Field id="bankName" label="금융기관" hint="같은 금융기관 합계가 1억 원(예금자보호 한도)을 넘으면 알려드립니다.">
        <Input
          id="bankName"
          maxLength={50}
          autoComplete="off"
          placeholder="선택 입력"
          value={bankName}
          onChange={(event) => setBankName(event.target.value)}
        />
      </Field>

      {isInstallment && (
        <Field id="paymentType" label="납입 방식">
          <NativeSelect
            id="paymentType"
            className="w-full"
            value={paymentType}
            onChange={(event) => setPaymentType(event.target.value as SavingPaymentType)}
          >
            {PAYMENT_TYPE_OPTIONS.map((option) => (
              <NativeSelectOption key={option} value={option}>
                {option === 'WeeklyIncreasing' ? '26주 (매주 첫 주 금액만큼 증액)' : PAYMENT_TYPE_LABELS[option]}
              </NativeSelectOption>
            ))}
          </NativeSelect>
        </Field>
      )}

      {isFree && (
        <Field id="targetAmount" label="목표 금액 (선택)">
          <AmountInput id="targetAmount" value={targetAmount} onChange={setTargetAmount} />
        </Field>
      )}

      {/* 예금은 원금 한 번만 넣으므로 계획 금액이 없다 */}
      {!isDeposit && (
        <Field id="plannedAmount" label={plannedLabel}>
          <AmountInput
            id="plannedAmount"
            required={isPlannedRequired}
            placeholder="0"
            value={plannedAmount}
            onChange={setPlannedAmount}
          />
        </Field>
      )}

      {/* 날짜 두 칸은 PC에서 한 줄에 */}
      <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
        <Field id="startDate" label={isFree ? '시작일' : '가입일'}>
          <Input
            id="startDate"
            type="date"
            required
            value={startDate}
            onChange={(event) => setStartDate(event.target.value)}
          />
        </Field>
        <Field id="maturityDate" label={isFree ? '목표일 (선택)' : '만기일'}>
          {/* min: 시작일 이전 날짜는 달력에서 고를 수 없게 한다 (최종 검사는 Backend) */}
          <Input
            id="maturityDate"
            type="date"
            required={!isFree}
            min={startDate}
            value={maturityDate}
            onChange={(event) => setMaturityDate(event.target.value)}
          />
        </Field>
      </div>

      <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
        <Field id="interestRate" label={isFree ? '연이율 % (선택)' : '연이율 %'}>
          {/* inputMode="decimal": 모바일에서 소수점이 있는 숫자 키패드.
              pattern: 정수 + (선택) 소수점 아래 3자리까지. Backend 규칙(0~100, 소수 셋째 자리)과 맞춘다 */}
          <Input
            id="interestRate"
            inputMode="decimal"
            autoComplete="off"
            pattern="\d{1,3}(\.\d{1,3})?"
            placeholder="예: 3.5"
            required={!isFree}
            value={interestRate}
            onChange={(event) => setInterestRate(event.target.value)}
          />
        </Field>
        <Field id="interestMethod" label="이자 방식">
          <NativeSelect
            id="interestMethod"
            className="w-full"
            value={interestMethod}
            onChange={(event) => setInterestMethod(event.target.value as InterestMethod)}
          >
            <NativeSelectOption value="Simple">단리</NativeSelectOption>
            <NativeSelectOption value="MonthlyCompound">월복리</NativeSelectOption>
          </NativeSelect>
        </Field>
      </div>

      <Field id="taxRate" label="이자 세금">
        <NativeSelect id="taxRate" className="w-full" value={taxRate} onChange={(event) => setTaxRate(event.target.value)}>
          {TAX_OPTIONS.map((option) => (
            <NativeSelectOption key={option.value} value={option.value}>
              {option.label}
            </NativeSelectOption>
          ))}
        </NativeSelect>
      </Field>

      {/* 새로 가입 / 이미 가입한 상품 */}
      <div className="grid grid-cols-2 gap-2">
        <Button type="button" variant={isExisting ? 'outline' : 'default'} aria-pressed={!isExisting} onClick={() => setIsExisting(false)}>
          새로 가입
        </Button>
        <Button type="button" variant={isExisting ? 'default' : 'outline'} aria-pressed={isExisting} onClick={() => setIsExisting(true)}>
          이미 가입한 상품
        </Button>
      </div>

      {isExisting ? (
        <Field
          id="openingAmount"
          label={openingLabel}
          hint="현재 금액에는 들어가지만, 이번 달 저금 합계에는 들어가지 않습니다."
        >
          <AmountInput id="openingAmount" required value={openingAmount} onChange={setOpeningAmount} />
        </Field>
      ) : (
        <p className="text-sm text-muted-foreground">
          {isDeposit ? '원금은 저장 후 상세 화면에서 입금으로 기록합니다.' : '넣은 돈은 저장 후 상세 화면에서 입금으로 기록합니다.'}
        </p>
      )}

      <Field id="savingMemo" label="메모">
        <Input
          id="savingMemo"
          maxLength={100}
          autoComplete="off"
          placeholder="선택 입력"
          value={memo}
          onChange={(event) => setMemo(event.target.value)}
        />
      </Field>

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
          {isSaving ? '저장 중...' : '저장'}
        </Button>
      </DialogFooter>
    </form>
  )
}

// 라벨 + 입력칸 + (선택) 도움말 한 묶음. 칸이 많아서 같은 모양을 반복하지 않으려고 만들었다.
// [children] 컴포넌트 태그 사이에 넣은 내용(<Field>여기</Field>)이 children props로 들어온다.
//   ReactNode: JSX·문자열·null 등 "화면에 그릴 수 있는 것"의 타입
function Field({ id, label, hint, children }: { id: string; label: string; hint?: string; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-2">
      <Label htmlFor={id}>{label}</Label>
      {children}
      {hint && <p className="text-xs text-muted-foreground">{hint}</p>}
    </div>
  )
}

export default SavingFormDialog
