import { useState, type FormEvent, type ReactNode } from 'react'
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
  type Saving,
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
  // 수정할 저금. 없으면(undefined) 새로 등록한다
  saving?: Saving
  // 수정할 때 기존 금액. 저금 응답에는 없고 상세의 기록 목록(Opening 기록)에 있어서 부모가 찾아 넘긴다
  openingAmount?: number
  // 저장·삭제는 부모(SavingsPage, SavingDetailPage)가 한다. 컴포넌트는 입력값만 넘긴다 (TransactionFormDialog 설명 참고)
  onSubmit: (input: SavingInput) => Promise<void>
  // 수정할 때만 (삭제 버튼)
  onDelete?: () => Promise<void>
}

// 저금 등록·수정 팝업
function SavingFormDialog({ open, onOpenChange, ...formProps }: SavingFormDialogProps) {
  const isEdit = formProps.saving !== undefined
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      {/* 칸이 많아서 화면보다 길어질 수 있다. max-h + overflow-y-auto로 팝업 안에서 스크롤한다 */}
      <DialogContent className="max-h-[90svh] overflow-y-auto">
        <DialogHeader>
          <DialogTitle>{isEdit ? '저금 수정' : '저금 등록'}</DialogTitle>
          <DialogDescription>
            {isEdit
              ? '종류는 바꿀 수 없습니다. 금액·이자는 저장 후 다시 계산됩니다.'
              : '자유저금·적금·예금을 등록하세요. 금액·이자는 저장 후 자동으로 계산됩니다.'}
          </DialogDescription>
        </DialogHeader>
        {/* 닫히면 폼이 사라져서(unmount) 다시 열면 처음 값(등록이면 빈 칸, 수정이면 그 저금 값)부터 시작한다
            (TransactionFormDialog 설명 참고) */}
        <SavingForm {...formProps} onCancel={() => onOpenChange(false)} />
      </DialogContent>
    </Dialog>
  )
}

interface SavingFormProps {
  saving?: Saving
  openingAmount?: number
  onSubmit: (input: SavingInput) => Promise<void>
  onDelete?: () => Promise<void>
  onCancel: () => void
}

// 숫자 → 입력칸 문자열. 값이 없으면 빈 칸 (수정할 때 기존 값을 채우는 용도)
const toText = (value: number | undefined) => value?.toString() ?? ''

function SavingForm({ saving, openingAmount: initialOpening, onSubmit, onDelete, onCancel }: SavingFormProps) {
  // 수정이면 그 저금 값으로, 등록이면 기본값으로 시작한다 (?. 와 ?? 설명은 TransactionFormDialog 참고)
  const [kind, setKind] = useState<SavingKind>(saving?.kind ?? 'Installment')
  // 새로 가입 / 이미 가입해 진행 중인 상품. 진행 중이면 "기존 금액" 칸이 나온다 (결정 D24)
  // 수정할 때는 기존 금액 기록이 있으면 "이미 가입한 상품"으로 시작한다
  const [isExisting, setIsExisting] = useState(initialOpening !== undefined)
  const [name, setName] = useState(saving?.name ?? '')
  const [bankName, setBankName] = useState(saving?.bankName ?? '')
  const [startDate, setStartDate] = useState(() => saving?.startDate ?? getToday())
  const [maturityDate, setMaturityDate] = useState(saving?.maturityDate ?? '')
  const [targetAmount, setTargetAmount] = useState(toText(saving?.targetAmount))
  const [paymentType, setPaymentType] = useState<SavingPaymentType>(saving?.paymentType ?? 'Fixed')
  const [plannedAmount, setPlannedAmount] = useState(toText(saving?.plannedAmount))
  const [interestRate, setInterestRate] = useState(toText(saving?.interestRate))
  const [interestMethod, setInterestMethod] = useState<InterestMethod>(saving?.interestMethod ?? 'Simple')
  const [taxRate, setTaxRate] = useState(saving?.taxRate.toString() ?? '15.4')
  const [openingAmount, setOpeningAmount] = useState(toText(initialOpening))
  const [memo, setMemo] = useState(saving?.memo ?? '')
  const [isSaving, setIsSaving] = useState(false)
  const [error, setError] = useState('')

  const isEdit = saving !== undefined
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

  // 저장된 세율이 선택지에 없으면(API로 다른 값을 넣은 경우 등) 그 값도 선택지에 넣어 그대로 보이게 한다
  const taxOptions = TAX_OPTIONS.some((o) => Number(o.value) === Number(taxRate))
    ? TAX_OPTIONS
    : [...TAX_OPTIONS, { value: taxRate, label: `${taxRate}%` }]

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
        // 수정에서 "새로 가입"으로 바꾸면 비워서 보낸다 → Backend가 기존 금액 기록을 지운다 (PUT은 "전체를 이 값으로 바꾸기")
        openingAmount: isExisting ? toNumber(openingAmount) : undefined,
      })
    } catch (err) {
      setError(err instanceof Error ? err.message : '저장하지 못했습니다.')
    } finally {
      setIsSaving(false)
    }
  }

  async function handleDelete() {
    if (!onDelete) return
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
      {/* 종류 선택 (거래 폼의 지출/수입 버튼과 같은 방식) */}
      <div className="grid grid-cols-3 gap-2">
        {KIND_OPTIONS.map((option) => (
          <Button
            key={option}
            type="button"
            variant={kind === option ? 'default' : 'outline'}
            aria-pressed={kind === option}
            // 수정할 때는 종류를 바꿀 수 없다 (이미 있는 기록이 다른 종류 규칙에 맞지 않을 수 있어서, Backend도 거절)
            disabled={isEdit && kind !== option}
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
          {taxOptions.map((option) => (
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
        {isEdit && onDelete && (
          <AlertDialog>
            <AlertDialogTrigger asChild>
              <Button type="button" variant="destructive" className="sm:mr-auto" disabled={isSaving}>
                삭제
              </Button>
            </AlertDialogTrigger>
            <AlertDialogContent>
              <AlertDialogHeader>
                <AlertDialogTitle>이 저금을 삭제할까요?</AlertDialogTitle>
                <AlertDialogDescription>
                  모든 기록과, 가계부에 함께 기록한 이자 수입도 삭제됩니다. 되돌릴 수 없습니다. 기록을 남기려면 삭제 대신
                  보관하세요.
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
