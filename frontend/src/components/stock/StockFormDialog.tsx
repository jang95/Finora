import { useRef, useState, type FormEvent, type ReactNode, type RefObject } from 'react'
import DecimalInput from '@/components/common/DecimalInput'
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
import { cn } from '@/lib/utils'
import { parseDecimalInput } from '@/utils/decimal'
import type { Account } from '@/types/asset'
import { CURRENCY_OPTIONS, type Stock, type StockInput } from '@/types/stock'

interface StockFormDialogProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  stock: Stock | null // 수정할 종목. null이면 새로 등록
  accounts: Account[] // 고를 수 있는 증권 계좌 (사용 중인 것 + 이 종목의 지금 계좌)
  hasTrades: boolean // 거래가 있으면 계좌를 바꿀 수 없다 (Backend 규칙)
  onSubmit: (input: StockInput) => Promise<void>
  onDelete: () => Promise<void>
}

// 종목 등록·수정 팝업. 현재가도 여기서 고친다 (시세 API는 Phase 11)
function StockFormDialog({ open, onOpenChange, ...formProps }: StockFormDialogProps) {
  const isEdit = formProps.stock !== null
  // useRef: 화면의 입력칸(DOM)을 가리키는 상자. priceRef.current가 그 입력칸이다 (값이 바뀌어도 다시 그리지 않는다)
  const priceRef = useRef<HTMLInputElement>(null)
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      {/* max-h + overflow-y-auto: 작은 휴대폰 화면에서 팝업이 길면 안에서 스크롤한다 (SavingFormDialog와 같음)
          onOpenAutoFocus: 팝업이 열릴 때 처음 포커스할 칸. 수정은 가장 자주 바꾸는 현재가로 (기본은 첫 입력칸) */}
      <DialogContent
        className="max-h-[90svh] overflow-y-auto"
        onOpenAutoFocus={(event) => {
          if (!isEdit) return
          event.preventDefault()
          priceRef.current?.focus()
        }}
      >
        <DialogHeader>
          <DialogTitle>{isEdit ? '종목 수정' : '종목 등록'}</DialogTitle>
          <DialogDescription>
            {isEdit ? '현재가를 바꾸면 평가금액과 평가손익이 다시 계산됩니다.' : '증권 계좌에 가진 종목을 등록하세요.'}
          </DialogDescription>
        </DialogHeader>
        {/* Radix Dialog는 닫히면 안의 내용을 화면에서 없앤다(unmount) → 열 때마다 새 폼이 만들어져 지난번 입력이 남지 않는다 */}
        <StockForm {...formProps} priceRef={priceRef} onCancel={() => onOpenChange(false)} />
      </DialogContent>
    </Dialog>
  )
}

type StockFormProps = Omit<StockFormDialogProps, 'open' | 'onOpenChange'> & {
  onCancel: () => void
  priceRef: RefObject<HTMLInputElement | null>
}

function StockForm({ stock, accounts, hasTrades, onSubmit, onDelete, onCancel, priceRef }: StockFormProps) {
  // 계좌가 하나뿐이면 처음부터 골라 둔다
  const [accountId, setAccountId] = useState(() => String(stock?.accountId ?? (accounts.length === 1 ? accounts[0].id : '')))
  const [name, setName] = useState(stock?.name ?? '')
  const [symbol, setSymbol] = useState(stock?.symbol ?? '')
  // 숫자 칸은 문자열로 들고 있다 (DecimalInput 설명 참고). 없으면 빈 칸
  const [currency, setCurrency] = useState(stock?.currency ?? 'KRW')
  const [currentPrice, setCurrentPrice] = useState(stock?.currentPrice?.toString() ?? '')
  // 외화 종목의 지금 환율. 평가금액(원화) = 현재가 × 이 환율
  const [currentRate, setCurrentRate] = useState(stock?.currentExchangeRate?.toString() ?? '')
  // 새 종목은 빈 칸 → 보내지 않으면 Backend 기본값. 수정이면 지금 비율로 채운다
  const [feeRate, setFeeRate] = useState(stock?.feeRate.toString() ?? '')
  const [sellTaxRate, setSellTaxRate] = useState(stock?.sellTaxRate.toString() ?? '')

  // 원화 ↔ 외화로 바꾸면 수수료·세금률도 그 시장의 기본값으로 바꿔 준다 (국내 0.015%/0.2%, 해외 0.25%/0%).
  // 그대로 두면 미국 주식에 국내 증권거래세 0.2%가 남는 식의 실수가 생긴다. 외화끼리(USD → JPY) 바꿀 때는 그대로 둔다
  function changeCurrency(next: string) {
    if ((next === 'KRW') !== (currency === 'KRW')) {
      setFeeRate(next === 'KRW' ? '0.015' : '0.25')
      setSellTaxRate(next === 'KRW' ? '0.2' : '0')
    }
    setCurrency(next)
  }
  const [isSaving, setIsSaving] = useState(false)
  const [error, setError] = useState('')

  const isEdit = stock !== null
  const isForeign = currency !== 'KRW'

  // 빈 칸이면 undefined (JSON에서 빠짐), 아니면 숫자. Number('0.015') → 0.015
  // 입력칸 문자열 → 숫자 (빈 칸, 입력 중인 "0."은 undefined. utils/decimal.ts 설명 참고)
  const toNumber = parseDecimalInput

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setError('')
    setIsSaving(true)
    try {
      await onSubmit({
        accountId: Number(accountId),
        name: name.trim(),
        symbol: symbol.trim() || undefined,
        currency,
        currentPrice: toNumber(currentPrice),
        // 원화 종목은 환율을 보내지 않는다 (Backend도 버린다)
        currentExchangeRate: isForeign ? toNumber(currentRate) : undefined,
        feeRate: toNumber(feeRate),
        sellTaxRate: toNumber(sellTaxRate),
      })
    } catch (err) {
      // Backend 검사 문구(예: "같은 계좌에 같은 이름의 종목이 있습니다.")가 ApiError.message로 온다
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
      setIsSaving(false)
    }
  }

  return (
    <form onSubmit={handleSubmit} className="flex flex-col gap-4">
      <Field id="stockAccount" label="증권 계좌">
        <NativeSelect
          id="stockAccount"
          className="w-full"
          required
          // 거래가 생긴 뒤에는 돈이 오간 계좌가 통째로 바뀌므로 고정한다
          disabled={isEdit && hasTrades}
          value={accountId}
          onChange={(event) => setAccountId(event.target.value)}
        >
          <NativeSelectOption value="" disabled>
            계좌 선택
          </NativeSelectOption>
          {accounts.map((account) => (
            <NativeSelectOption key={account.id} value={account.id}>
              {account.name}
            </NativeSelectOption>
          ))}
        </NativeSelect>
        {isEdit && hasTrades && <Hint>거래가 있는 종목은 계좌를 바꿀 수 없습니다.</Hint>}
      </Field>

      <Field id="stockName" label="종목 이름">
        <Input
          id="stockName"
          required
          autoComplete="off"
          maxLength={50}
          placeholder="예: 가짜전자"
          value={name}
          onChange={(event) => setName(event.target.value)}
        />
      </Field>

      <Field id="stockSymbol" label="종목코드 (선택)">
        <Input
          id="stockSymbol"
          autoComplete="off"
          maxLength={20}
          placeholder="예: 000000"
          value={symbol}
          onChange={(event) => setSymbol(event.target.value)}
        />
      </Field>

      <Field id="stockCurrency" label="거래 통화">
        <NativeSelect
          id="stockCurrency"
          className="w-full"
          // 거래가 생긴 뒤에는 적어 둔 단가의 단위가 통째로 바뀌므로 고정한다 (Backend도 막는다)
          disabled={isEdit && hasTrades}
          value={currency}
          onChange={(event) => changeCurrency(event.target.value)}
        >
          {CURRENCY_OPTIONS.map((option) => (
            <NativeSelectOption key={option.code} value={option.code}>
              {option.label}
            </NativeSelectOption>
          ))}
        </NativeSelect>
        {isEdit && hasTrades ? (
          <Hint>거래가 있는 종목은 통화를 바꿀 수 없습니다.</Hint>
        ) : (
          isForeign && <Hint>단가·수수료는 {currency}로 적고, 거래마다 그때의 환율을 함께 적습니다.</Hint>
        )}
      </Field>

      <Field id="stockPrice" label={isForeign ? `현재가 (${currency}, 선택)` : '현재가 (선택)'}>
        <DecimalInput id="stockPrice" ref={priceRef} maxDecimals={6} value={currentPrice} onChange={setCurrentPrice} />
        <Hint>비워 두면 평가금액 대신 매입금액으로 보여줍니다.</Hint>
      </Field>

      {isForeign && (
        <Field id="stockRate" label={`지금 환율 (1 ${currency} = ? 원)`}>
          <DecimalInput id="stockRate" maxDecimals={4} placeholder="예: 1350.5" value={currentRate} onChange={setCurrentRate} />
          <Hint>
            현재가를 원화로 바꿀 때 씁니다. 현재가와 환율이 모두 있어야 평가손익을 계산합니다.
            {currency === 'JPY' && ' 엔화는 1엔 기준입니다 (100엔당 920원이면 9.2).'}
          </Hint>
        </Field>
      )}

      {/* sm 이상: 두 비율 칸을 나란히 */}
      <div className="grid gap-4 sm:grid-cols-2">
        <Field id="stockFeeRate" label="수수료율 (%)">
          <DecimalInput id="stockFeeRate" maxDecimals={4} placeholder={isForeign ? '0.25' : '0.015'} value={feeRate} onChange={setFeeRate} />
        </Field>
        <Field id="stockTaxRate" label="매도 세금률 (%)">
          <DecimalInput id="stockTaxRate" maxDecimals={4} placeholder={isForeign ? '0' : '0.2'} value={sellTaxRate} onChange={setSellTaxRate} />
        </Field>
      </div>
      <Hint className="-mt-2">
        평가손익에서 "지금 팔면 낼 수수료·세금"을 추정할 때 씁니다 (키움 잔고 화면과 같은 방식).{' '}
        {isEdit
          ? '비워 두면 지금 값을 유지합니다.'
          : isForeign
            ? '비워 두면 기본값(0.25%, 0%)입니다. 해외주식 수수료는 증권사마다 다르니 내 수수료율로 고치세요.'
            : '비워 두면 기본값(0.015%, 0.2%)입니다.'}
      </Hint>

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
                <AlertDialogTitle>"{stock.name}" 종목을 삭제할까요?</AlertDialogTitle>
                <AlertDialogDescription>
                  모든 거래내역과, 배당과 함께 기록한 가계부 수입도 삭제됩니다. 증권 계좌 예수금도 그만큼 바뀝니다. 되돌릴 수
                  없습니다.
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

// 이름표 + 입력칸 묶음
function Field({ id, label, children }: { id: string; label: string; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-2">
      <Label htmlFor={id}>{label}</Label>
      {children}
    </div>
  )
}

// 입력칸 아래 작은 안내 글
function Hint({ children, className }: { children: ReactNode; className?: string }) {
  return <p className={cn('text-xs text-muted-foreground', className)}>{children}</p>
}

export default StockFormDialog
