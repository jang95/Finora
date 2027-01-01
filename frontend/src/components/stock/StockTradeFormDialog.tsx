import { useState, type FormEvent, type ReactNode } from 'react'
import { useQuery } from '@tanstack/react-query'
import DateInput from '@/components/common/DateInput'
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
import { cn } from '@/lib/utils'
import { exchangeRatesQueryKey, getLatestExchangeRates } from '@/services/marketDataService'
import { parseDecimalInput } from '@/utils/decimal'
import type { Category } from '@/types/category'
import { TRADE_TYPE_LABELS, type StockTrade, type StockTradeInput, type StockTradeType } from '@/types/stock'
import { flattenCategoryTree } from '@/utils/categoryTree'
import { formatExchangeRate, formatMonthDay, formatQuantity } from '@/utils/format'
import { getToday } from '@/utils/yearMonth'

const TYPE_OPTIONS: StockTradeType[] = ['Buy', 'Sell', 'Dividend']

interface StockTradeFormDialogProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  trade: StockTrade | null // 수정할 거래. null이면 새로 추가
  holdingQuantity: number // 지금 보유수량 (매도할 때 안내)
  currency: string // 종목 통화. 외화면 단가·수수료를 그 통화로 받고 거래 환율 칸을 보여준다
  categories: Category[] // 배당 수입 카테고리를 고를 목록 (수입·지출 전체를 받아 수입만 쓴다)
  onSubmit: (input: StockTradeInput) => Promise<void>
  onDelete: () => Promise<void>
}

// 매수·매도·배당 추가·수정 팝업 (결정 D31)
function StockTradeFormDialog({ open, onOpenChange, ...formProps }: StockTradeFormDialogProps) {
  const isEdit = formProps.trade !== null
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      {/* 작은 휴대폰 화면에서 길어지면 안에서 스크롤 (StockFormDialog 설명 참고) */}
      <DialogContent className="max-h-[90svh] overflow-y-auto">
        <DialogHeader>
          <DialogTitle>{isEdit ? '거래 수정' : '거래 추가'}</DialogTitle>
          <DialogDescription>증권사 앱의 체결 내역을 보고 입력하세요.</DialogDescription>
        </DialogHeader>
        {/* 닫히면 Radix가 내용을 없애서 열 때마다 새 폼이 된다 (StockFormDialog 설명 참고) */}
        <StockTradeForm {...formProps} onCancel={() => onOpenChange(false)} />
      </DialogContent>
    </Dialog>
  )
}

type StockTradeFormProps = Omit<StockTradeFormDialogProps, 'open' | 'onOpenChange'> & { onCancel: () => void }

function StockTradeForm({ trade, holdingQuantity, currency, categories, onSubmit, onDelete, onCancel }: StockTradeFormProps) {
  const [type, setType] = useState<StockTradeType>(trade?.type ?? 'Buy')
  const [date, setDate] = useState(() => trade?.date ?? getToday())
  // 숫자 칸은 문자열 (DecimalInput 설명 참고). 0은 "입력 안 함"이라 빈 칸으로 시작한다
  const initial = (value: number | undefined) => (value ? value.toString() : '')
  const [quantity, setQuantity] = useState(initial(trade?.quantity))
  const [price, setPrice] = useState(initial(trade?.price))
  const [amount, setAmount] = useState(initial(trade?.amount))
  const [fee, setFee] = useState(initial(trade?.fee))
  const [tax, setTax] = useState(initial(trade?.tax))
  // 외화 종목의 거래 환율 (1 외화 = ? 원). 이 값으로 예수금·가계부 수입(원화)이 계산된다
  const [exchangeRate, setExchangeRate] = useState(initial(trade?.exchangeRate))
  // 사용자가 거래 환율 칸을 직접 건드렸는지. 건드리기 전에는 그날 환율(아래 dayRate)을 기본값으로 보여준다
  const [isRateEdited, setIsRateEdited] = useState(false)
  const [memo, setMemo] = useState(trade?.memo ?? '')
  // 배당을 가계부 수입으로도 기록할지. 새 거래는 켬. 수정이면 지금 연결돼 있는지로 시작 (매수·매도를 배당으로 바꾸면 켬)
  const [recordAsIncome, setRecordAsIncome] = useState(
    trade === null || trade.type !== 'Dividend' || trade.transactionId !== undefined,
  )
  // 처음 고를 카테고리: 수정이면 지금 카테고리, 새 기록이면 내 "배당" 수입 카테고리 (Backend 기본값과 같다).
  // 실제 Id로 골라 두어야 "다른 카테고리 → 배당"으로 되돌릴 때도 그 Id가 전송된다. 값은 select가 다루기 쉽게 문자열로
  const [categoryId, setCategoryId] = useState(() => {
    const dividendCategory = categories.find((c) => c.type === 'Income' && c.parentId === null && c.name === '배당')
    return (trade?.categoryId ?? dividendCategory?.id)?.toString() ?? ''
  })
  const [isSaving, setIsSaving] = useState(false)
  const [error, setError] = useState('')

  const isEdit = trade !== null
  const isDividend = type === 'Dividend'
  const isForeign = currency !== 'KRW'

  // 그 거래일(없으면 그 전 가장 최근)의 공용 환율 (결정 D37). 새 거래의 "거래 환율" 기본값으로 쓴다.
  // 날짜를 queryKey에 넣어서 날짜를 바꾸면 그날 환율을 새로 불러온다. 입력 중인 날짜(빈 값)로는 부르지 않는다
  const isNewForeignTrade = isForeign && !isEdit
  const ratesQuery = useQuery({
    queryKey: exchangeRatesQueryKey(date),
    queryFn: () => getLatestExchangeRates(date),
    enabled: isNewForeignTrade && /^\d{4}-\d{2}-\d{2}$/.test(date),
    staleTime: 10 * 60 * 1000,
  })
  const dayRate = ratesQuery.data?.find((r) => r.currency === currency)
  // 칸에 보이는 값: 직접 건드렸거나 수정 중이면 그 값, 아니면 그날 환율(없으면 빈 칸).
  // useEffect로 상태에 복사하지 않고 그릴 때 계산한다 → 날짜를 바꾸면 기본값도 저절로 따라 바뀐다
  const usesDayRate = isNewForeignTrade && !isRateEdited && dayRate !== undefined
  const rateText = usesDayRate ? dayRate.rate.toString() : exchangeRate
  // 금액 칸 이름 뒤에 붙일 통화. 원화 종목은 붙이지 않는다 → "체결 단가 (USD)"
  const unit = isForeign ? ` (${currency})` : ''
  // 수입 카테고리만, 대분류 › 하위 순서로 펼친다 (거래 입력 화면과 같은 방식)
  const incomeRows = flattenCategoryTree(categories.filter((c) => c.type === 'Income'))

  // 입력칸 문자열 → 숫자 (빈 칸, 입력 중인 "0."은 undefined. utils/decimal.ts 설명 참고)
  const toNumber = parseDecimalInput
  // 매도 안내에 쓸 "팔 수 있는 수량": 이미 기록한 매도를 고칠 때는 그 매도만큼 지금 보유에서 빠져 있으니 더해서 보여준다
  const sellableQuantity = holdingQuantity + (trade?.type === 'Sell' ? trade.quantity : 0)

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setError('')
    setIsSaving(true)
    try {
      // 종류에 맞는 칸만 보낸다. 다른 칸에 남은 값은 보내지 않는다 (종류를 바꿨을 때 옛 값이 섞이지 않게)
      await onSubmit({
        date,
        type,
        quantity: isDividend ? undefined : toNumber(quantity),
        price: isDividend ? undefined : toNumber(price),
        amount: isDividend ? toNumber(amount) : undefined,
        fee: isDividend ? undefined : toNumber(fee),
        // 매수에는 세금이 없다 (Backend도 거절한다)
        tax: type === 'Buy' ? undefined : toNumber(tax),
        memo: memo.trim() || undefined,
        // 배당이면 항상 보낸다. 보내지 않으면 Backend는 "지금 상태 유지"로 처리한다
        recordAsIncome: isDividend ? recordAsIncome : undefined,
        categoryId: isDividend && recordAsIncome && categoryId !== '' ? Number(categoryId) : undefined,
        exchangeRate: isForeign ? toNumber(rateText) : undefined,
      })
    } catch (err) {
      // 예: "그날 보유한 수량보다 많이 팔 수 없습니다."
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
      // 예: 이 매수를 지우면 뒤의 매도가 보유수량을 넘는 경우 (409)
      setError(err instanceof Error ? err.message : '삭제하지 못했습니다.')
      setIsSaving(false)
    }
  }

  return (
    <form onSubmit={handleSubmit} className="flex flex-col gap-4">
      {/* 종류 선택. role="group" + aria-label: 화면낭독기가 세 버튼을 "거래 종류" 묶음으로 읽는다 */}
      <div role="group" aria-label="거래 종류" className="grid grid-cols-3 gap-2">
        {TYPE_OPTIONS.map((option) => (
          <Button
            key={option}
            type="button"
            variant={type === option ? 'default' : 'outline'}
            aria-pressed={type === option}
            onClick={() => setType(option)}
          >
            {TRADE_TYPE_LABELS[option]}
          </Button>
        ))}
      </div>

      <Field id="tradeDate" label={isDividend ? '받은 날' : '체결일'}>
        <DateInput id="tradeDate" required max={getToday()} value={date} onChange={(event) => setDate(event.target.value)} />
      </Field>

      {isForeign && (
        <Field id="tradeRate" label={`거래 환율 (1 ${currency} = ? 원)`}>
          <DecimalInput
            id="tradeRate"
            required
            maxDecimals={4}
            placeholder="예: 1350.5"
            value={rateText}
            onChange={(value) => {
              setExchangeRate(value)
              setIsRateEdited(true)
            }}
          />
          <Hint>
            {usesDayRate &&
              `${formatMonthDay(dayRate.rateDate)} 매매기준율(${formatExchangeRate(dayRate.rate)}, 한국수출입은행)로 채웠습니다. `}
            증권사 체결 내역의 적용 환율과 다르면 고치세요. 예수금과 가계부 수입을 원화로 계산할 때 씁니다.
            {currency === 'JPY' && ' 엔화는 1엔 기준입니다 (100엔당 920원이면 9.2).'}
          </Hint>
        </Field>
      )}

      {isDividend ? (
        <>
          <Field id="tradeAmount" label={`배당금${unit} (세전)`}>
            <DecimalInput id="tradeAmount" required maxDecimals={2} value={amount} onChange={setAmount} />
          </Field>
          <Field id="tradeTax" label={`배당 세금${unit} (선택)`}>
            <DecimalInput id="tradeTax" maxDecimals={2} value={tax} onChange={setTax} />
            <Hint>증권사 입금 내역의 원천징수 세금. 세금을 뺀 금액이 예수금과 가계부 수입이 됩니다.</Hint>
          </Field>
        </>
      ) : (
        <>
          {/* 수량·단가를 sm 이상에서 나란히 */}
          <div className="grid gap-4 sm:grid-cols-2">
            <Field id="tradeQuantity" label="수량 (주)">
              <DecimalInput id="tradeQuantity" required maxDecimals={6} value={quantity} onChange={setQuantity} />
              {/* 수량 칸 바로 아래에 둔다 (모바일에서 칸이 위아래로 쌓여도 수량 옆에 붙어 있게) */}
              {type === 'Sell' && <Hint>팔 수 있는 수량: {formatQuantity(sellableQuantity)}</Hint>}
            </Field>
            <Field id="tradePrice" label={`체결 단가${unit}`}>
              <DecimalInput id="tradePrice" required maxDecimals={6} value={price} onChange={setPrice} />
            </Field>
          </div>
          <div className="grid gap-4 sm:grid-cols-2">
            <Field id="tradeFee" label={`수수료${unit} (선택)`}>
              <DecimalInput id="tradeFee" maxDecimals={2} value={fee} onChange={setFee} />
            </Field>
            {/* 세금(증권거래세)은 팔 때만 낸다 */}
            {type === 'Sell' && (
              <Field id="tradeTax" label={`세금${unit} (선택)`}>
                <DecimalInput id="tradeTax" maxDecimals={2} value={tax} onChange={setTax} />
              </Field>
            )}
          </div>
        </>
      )}

      {isDividend && (
        <div className="flex flex-col gap-3 rounded-lg border p-3">
          <div className="flex items-start gap-2">
            {/* onCheckedChange 설명은 SavingEntryFormDialog 참고 */}
            <Checkbox
              id="tradeRecordAsIncome"
              checked={recordAsIncome}
              onCheckedChange={(checked) => setRecordAsIncome(checked === true)}
            />
            <div className="flex flex-col gap-1">
              <Label htmlFor="tradeRecordAsIncome">가계부 수입으로도 기록</Label>
              {/* 매수·매도는 돈을 옮기는 것이라 수입·지출이 아니다. 배당만 새로 생긴 돈이라 수입으로 센다 (결정 D31) */}
              <p className="text-xs text-muted-foreground">세금을 뺀 금액이 같은 날짜로 기록되고, 이 거래와 함께 수정·삭제됩니다.</p>
            </div>
          </div>
          {recordAsIncome && (
            <Field id="tradeCategory" label="수입 카테고리">
              <NativeSelect
                id="tradeCategory"
                className="w-full"
                value={categoryId}
                onChange={(event) => setCategoryId(event.target.value)}
              >
                {/* "배당" 카테고리를 지워서 고를 값이 없을 때만 보이는 빈 선택지 (그대로 저장하면 Backend가 안내 문구를 돌려준다) */}
                {categoryId === '' && (
                  <NativeSelectOption value="" disabled>
                    카테고리 선택
                  </NativeSelectOption>
                )}
                {incomeRows.map(({ category, depth }) => (
                  <NativeSelectOption key={category.id} value={category.id}>
                    {/* select 안에서는 여백 클래스가 듣지 않아서, 하위 분류는 띄어쓰기(\u00A0 = 줄바꿈 없는 공백)로 들여쓴다 */}
                    {'\u00A0\u00A0'.repeat(depth - 1)}
                    {category.name}
                  </NativeSelectOption>
                ))}
              </NativeSelect>
            </Field>
          )}
        </div>
      )}

      <Field id="tradeMemo" label="메모">
        <Input
          id="tradeMemo"
          autoComplete="off"
          maxLength={100}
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
        {isEdit && (
          <AlertDialog>
            <AlertDialogTrigger asChild>
              <Button type="button" variant="destructive" className="sm:mr-auto" disabled={isSaving}>
                삭제
              </Button>
            </AlertDialogTrigger>
            <AlertDialogContent>
              <AlertDialogHeader>
                <AlertDialogTitle>이 거래를 삭제할까요?</AlertDialogTitle>
                <AlertDialogDescription>
                  {trade.transactionId !== undefined
                    ? '연결된 가계부 배당 수입도 함께 삭제됩니다. 되돌릴 수 없습니다.'
                    : '삭제한 거래는 되돌릴 수 없습니다.'}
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

function Field({ id, label, children }: { id: string; label: string; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-2">
      <Label htmlFor={id}>{label}</Label>
      {children}
    </div>
  )
}

function Hint({ children, className }: { children: ReactNode; className?: string }) {
  return <p className={cn('text-xs text-muted-foreground', className)}>{children}</p>
}

export default StockTradeFormDialog
