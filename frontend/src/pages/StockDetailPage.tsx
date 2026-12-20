import { useState, type ReactNode } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowDownLeft, ArrowUpRight, ChevronLeft, ChevronRight, Gift, Pencil, Plus, RefreshCw, type LucideIcon } from 'lucide-react'
import { Link, useNavigate, useParams } from 'react-router'
import MoneyText from '@/components/common/MoneyText'
import MarketDataFooter from '@/components/stock/MarketDataFooter'
import StockFormDialog from '@/components/stock/StockFormDialog'
import StockTradeFormDialog from '@/components/stock/StockTradeFormDialog'
import { Button } from '@/components/ui/button'
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { profitClass, TONE_CLASSES, type Tone } from '@/lib/tones'
import { useAutoQuote } from '@/hooks/useAutoQuote'
import { cn } from '@/lib/utils'
import { ApiError } from '@/services/api'
import { accountsQueryKey, getAccounts } from '@/services/assetService'
import type { Account } from '@/types/asset'
import { categoriesQueryKey, getCategories } from '@/services/categoryService'
import {
  addStockTrade,
  deleteStock,
  deleteStockTrade,
  getStockDetail,
  stockDetailQueryKey,
  stocksQueryKey,
  updateStock,
  updateStockTrade,
} from '@/services/stockService'
import { transactionsQueryKey } from '@/services/transactionService'
import { TRADE_TYPE_LABELS, type Stock, type StockInput, type StockTrade, type StockTradeInput, type StockTradeType } from '@/types/stock'
import {
  formatDate,
  formatExchangeRate,
  formatMoney,
  formatMonthDay,
  formatPercent,
  formatPrice,
  formatQuantity,
  formatSignedPrice,
} from '@/utils/format'
import { priceBasisLabel } from '@/utils/priceBasis'

// 종목 상세 (결정 D31): 보유수량·평균매수가·손익 + 거래내역 + 매수/매도/배당 입력
function StockDetailPage() {
  // useParams: 주소의 :id 자리 값 (router.tsx). 문자열이라 숫자로 바꾼다. /investments/abc면 NaN
  const stockId = Number(useParams().id)
  const queryClient = useQueryClient()
  const navigate = useNavigate()

  const [isTradeFormOpen, setIsTradeFormOpen] = useState(false)
  // 수정 중인 거래. null이면 새로 추가
  const [editingTrade, setEditingTrade] = useState<StockTrade | null>(null)
  const [isStockFormOpen, setIsStockFormOpen] = useState(false)

  const detailQuery = useQuery({
    queryKey: stockDetailQueryKey(stockId),
    queryFn: () => getStockDetail(stockId),
    // 잘못된 주소(숫자가 아님)면 요청하지 않는다
    enabled: Number.isInteger(stockId),
  })
  // 종목 수정 팝업의 계좌 선택 목록, 배당 팝업의 수입 카테고리 목록. 다른 화면과 같은 queryKey라 캐시를 같이 쓴다
  const accountsQuery = useQuery({ queryKey: accountsQueryKey, queryFn: getAccounts })
  const categoriesQuery = useQuery({ queryKey: categoriesQueryKey, queryFn: getCategories })

  // 거래가 바뀌면 낡는 데이터:
  // - ['stocks']: 이 상세 + 목록 + 합계
  // - ['accounts']: 증권 계좌 예수금 (매수는 빠지고 매도·배당은 더해진다)
  // - ['transactions']: 배당을 가계부 수입으로 기록하므로 가계부·대시보드·통계
  async function refresh() {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: stocksQueryKey }),
      queryClient.invalidateQueries({ queryKey: accountsQueryKey }),
      queryClient.invalidateQueries({ queryKey: transactionsQueryKey }),
    ])
  }

  function openTradeForm(trade: StockTrade | null) {
    setEditingTrade(trade)
    setIsTradeFormOpen(true)
  }

  async function handleTradeSubmit(input: StockTradeInput) {
    if (editingTrade === null) await addStockTrade(stockId, input)
    else await updateStockTrade(stockId, editingTrade.id, input)
    setIsTradeFormOpen(false)
    await refresh()
  }

  async function handleTradeDelete() {
    if (editingTrade === null) return
    await deleteStockTrade(stockId, editingTrade.id)
    setIsTradeFormOpen(false)
    await refresh()
  }

  async function handleStockUpdate(input: StockInput) {
    await updateStock(stockId, input)
    setIsStockFormOpen(false)
    // 계좌 이름이 거래 목록에 보이지는 않지만, 종목 이름은 배당 가계부 메모에 쓰인다 → 같이 새로 불러온다
    await refresh()
  }

  // "자동 시세로 되돌리기": 지금 값을 그대로 보내고 PriceSource만 Auto로 바꾼다.
  // Auto면 Backend가 원화 현재가(외화는 환율) 칸을 무시하므로, 직접 입력해 둔 값은 지워지지 않고 남는다 (결정 D37)
  async function handleRevertToAuto(stock: Stock) {
    await updateStock(stockId, {
      accountId: stock.accountId,
      name: stock.name,
      symbol: stock.symbol,
      currency: stock.currency,
      currentPrice: stock.currentPrice,
      currentExchangeRate: stock.currentExchangeRate,
      feeRate: stock.feeRate,
      sellTaxRate: stock.sellTaxRate,
      priceSource: 'Auto',
    })
    await refresh()
  }

  async function handleStockDelete() {
    await deleteStock(stockId)
    // 먼저 목록으로 이동한다. 남아 있으면 invalidate된 상세를 다시 불러오다 404가 난다 (SavingDetailPage 설명 참고)
    navigate('/investments')
    queryClient.removeQueries({ queryKey: stockDetailQueryKey(stockId) })
    await refresh()
  }

  if (!Number.isInteger(stockId) || detailQuery.error) {
    // 404(없거나 남의 종목)는 Backend가 문구 없이 보내서 맞는 문구로 바꾼다 (SavingDetailPage와 같은 방식)
    const error = detailQuery.error
    const message =
      error === null || (error instanceof ApiError && error.status === 404) ? '종목을 찾을 수 없습니다.' : error.message
    return (
      <div className="flex flex-col gap-4">
        <BackLink />
        <p role="alert" className="text-destructive">
          {message}
        </p>
      </div>
    )
  }
  if (detailQuery.data === undefined) {
    return <p className="text-muted-foreground">불러오는 중...</p>
  }

  const { stock, trades } = detailQuery.data
  // 수정 팝업의 계좌 목록: 사용 중인 증권 계좌 + 지금 계좌(사용 안 함이어도 보여야 선택 칸이 비지 않는다)
  const accountOptions = (accountsQuery.data ?? []).filter(
    (a) => a.type === 'Brokerage' && (a.isActive || a.id === stock.accountId),
  )
  // 계좌 목록을 아직 못 불러왔어도 지금 계좌는 선택지에 있어야 한다 (없으면 필수 선택 칸이 비어서 저장이 막힌다).
  // 화면에는 Id와 이름만 쓰므로 종목에 들어 있는 값으로 임시 계좌를 만든다. as Account: 나머지 칸은 쓰지 않는다고 TypeScript에 알려준다
  if (!accountOptions.some((a) => a.id === stock.accountId)) {
    accountOptions.push({ id: stock.accountId, name: stock.accountName } as Account)
  }

  return (
    <div className="flex flex-col gap-6">
      <BackLink />

      <StockHero stock={stock} />

      <div className="flex flex-wrap gap-2">
        {/* 현재가를 직접 고치는 일이 잦아서 버튼 이름에 드러낸다 (국내 종목은 자동 시세를 쓸 수도 있다, 결정 D37) */}
        <Button variant="outline" onClick={() => setIsStockFormOpen(true)}>
          <Pencil />
          현재가·종목 수정
        </Button>
        {stock.priceSource === 'Manual' && <RevertToAutoButton stock={stock} onRevert={() => handleRevertToAuto(stock)} />}
      </div>

      {/* PC(lg 이상): 왼쪽 요약 + 오른쪽 거래내역 2열 (SavingDetailPage와 같은 배치) */}
      <div className="grid gap-6 lg:grid-cols-[minmax(0,1fr)_minmax(0,26rem)] lg:items-start">
        <StockStats stock={stock} />

        <Card className="gap-0 pb-0 lg:sticky lg:top-8">
          <CardHeader className="border-b pb-4">
            <CardTitle className="text-lg">거래내역</CardTitle>
            <CardDescription>{trades.length}건</CardDescription>
            <CardAction>
              <Button onClick={() => openTradeForm(null)}>
                <Plus />
                거래 추가
              </Button>
            </CardAction>
          </CardHeader>
          {trades.length === 0 ? (
            <p className="px-6 py-8 text-center text-sm text-muted-foreground">
              아직 거래가 없습니다. 증권사 앱의 체결 내역을 보고 매수부터 입력하세요.
            </p>
          ) : (
            <ul className="divide-y">
              {trades.map((trade) => (
                <li key={trade.id}>
                  <TradeRow trade={trade} currency={stock.currency} onClick={() => openTradeForm(trade)} />
                </li>
              ))}
            </ul>
          )}
        </Card>
      </div>

      <StockTradeFormDialog
        open={isTradeFormOpen}
        onOpenChange={setIsTradeFormOpen}
        trade={editingTrade}
        holdingQuantity={stock.quantity}
        currency={stock.currency}
        categories={categoriesQuery.data ?? []}
        onSubmit={handleTradeSubmit}
        onDelete={handleTradeDelete}
      />

      <StockFormDialog
        open={isStockFormOpen}
        onOpenChange={setIsStockFormOpen}
        stock={stock}
        accounts={accountOptions}
        hasTrades={trades.length > 0}
        onSubmit={handleStockUpdate}
        onDelete={handleStockDelete}
      />

      <MarketDataFooter />
    </div>
  )
}

// 직접 입력으로 바꾼 종목을 다시 자동 시세로 (결정 D37). 자동으로 받을 값이 있을 때만 보인다
// (원화: 종목코드가 공용 종목 목록에 있음, 외화: 그 통화 환율이 있음 — 없는데 Auto로 보내면 Backend가 400)
function RevertToAutoButton({ stock, onRevert }: { stock: Stock; onRevert: () => Promise<void> }) {
  const quote = useAutoQuote(stock.currency, stock.symbol)
  const [isSaving, setIsSaving] = useState(false)
  const [error, setError] = useState('')
  if (quote === undefined) return null

  async function handleClick() {
    setError('')
    setIsSaving(true)
    try {
      await onRevert()
    } catch (err) {
      setError(err instanceof Error ? err.message : '바꾸지 못했습니다.')
    } finally {
      setIsSaving(false)
    }
  }

  const isForeign = stock.currency !== 'KRW'
  return (
    <div className="flex flex-col gap-1">
      <Button variant="outline" disabled={isSaving} onClick={handleClick}>
        <RefreshCw />
        {isSaving ? '바꾸는 중...' : isForeign ? '자동 환율로 되돌리기' : '자동 시세로 되돌리기'}
      </Button>
      <span className="text-xs text-muted-foreground">
        {isForeign
          ? `${formatMonthDay(quote.date)} 매매기준율 ${formatExchangeRate(quote.value)}`
          : `${formatMonthDay(quote.date)} 종가 ${formatPrice(quote.value, 'KRW')}`}
      </span>
      {error && (
        <p role="alert" className="text-xs text-destructive">
          {error}
        </p>
      )}
    </div>
  )
}

function BackLink() {
  return (
    <Button variant="link" className="h-auto self-start p-0" asChild>
      <Link to="/investments">
        <ChevronLeft />
        투자 목록
      </Link>
    </Button>
  )
}

// 대표 카드: 종목 이름 + 평가금액(현재가가 없으면 매입금액)을 크게. 저금 상세 대표 카드와 같은 모양
function StockHero({ stock }: { stock: Stock }) {
  const hasPrice = stock.marketValue !== undefined
  // 외화 종목은 통화도 꼬리표로 보여준다
  const tags = [stock.accountName, stock.symbol, stock.currency !== 'KRW' ? stock.currency : undefined].filter(Boolean)

  return (
    <Card className="relative overflow-hidden bg-primary text-primary-foreground ring-0 dark:bg-primary/20 dark:text-foreground dark:ring-1 dark:ring-primary/30">
      {/* 장식용 원 (SavingHero 설명 참고) */}
      <div aria-hidden="true" className="pointer-events-none absolute -top-20 -right-16 size-64 rounded-full bg-white/10 dark:bg-primary/15" />
      <CardContent className="relative flex flex-col gap-4">
        <div className="flex min-w-0 flex-col gap-1">
          {/* 긴 이름도 잘리지 않게 줄을 바꾼다 (break-words: 단어 중간이라도 넘치면 바꿈) */}
          <h1 className="text-2xl font-bold break-words sm:text-3xl">{stock.name}</h1>
          <div className="flex flex-wrap gap-1.5">
            {tags.map((tag) => (
              <span key={tag} className="rounded-full bg-white/15 px-2.5 py-0.5 text-xs font-medium dark:bg-primary/15">
                {tag}
              </span>
            ))}
          </div>
        </div>
        <div className="flex flex-col">
          <span className="text-sm font-medium">{hasPrice ? '평가금액' : '매입금액 (현재가 없음)'}</span>
          <MoneyText
            amount={stock.marketValue ?? stock.costBasis}
            className="text-3xl font-bold tracking-tight [overflow-wrap:anywhere] sm:text-4xl"
          />
          <span className="text-sm">보유 {formatQuantity(stock.quantity)}</span>
        </div>
      </CardContent>
    </Card>
  )
}

// 정보 타일 묶음: 평가손익(강조, 2칸) / 평균매수가 / 현재가 / 매입금액 / 실현손익 / 배당
// 외화 종목: 평균매수가·현재가는 그 통화로, 금액·손익은 원화로 (Backend StockResponse 설명 참고). 환율 타일이 하나 더 있다
function StockStats({ stock }: { stock: Stock }) {
  const isForeign = stock.currency !== 'KRW'
  return (
    <div className="grid grid-cols-2 gap-4">
      {/* 가장 중요한 값 하나는 2칸 + 포인트 색 테두리 (design-system.md "정보 타일") */}
      <Tile label="평가손익" className="col-span-2 ring-1 ring-primary/30">
        {stock.unrealizedProfit === undefined ? (
          <span className="text-sm text-muted-foreground">
            {isForeign ? '현재가와 지금 환율을 입력하면 계산합니다.' : '현재가를 입력하면 계산합니다.'}
          </span>
        ) : (
          <span className="flex flex-wrap items-baseline gap-x-2">
            <MoneyText amount={stock.unrealizedProfit} tone="profit" className="text-2xl font-bold tracking-tight sm:text-3xl" />
            {stock.returnRate !== undefined && (
              <span className={cn('font-semibold tabular-nums', profitClass(stock.returnRate))}>
                {formatPercent(stock.returnRate)}
              </span>
            )}
          </span>
        )}
        {/* 외화 종목: 원화 손익에는 환율 변화(환차익·환차손)가 들어 있다. 주가만의 손익을 외화로 따로 보여준다 */}
        {isForeign && stock.nativeUnrealizedProfit !== undefined && (
          <span className="text-sm break-keep text-muted-foreground">
            {stock.currency} 기준{' '}
            <span className={cn('font-semibold tabular-nums', profitClass(stock.nativeUnrealizedProfit))}>
              {formatSignedPrice(stock.nativeUnrealizedProfit, stock.currency)}
              {stock.nativeReturnRate !== undefined && ` (${formatPercent(stock.nativeReturnRate)})`}
            </span>
          </span>
        )}
        <span className="text-xs break-keep text-muted-foreground">
          지금 팔면 낼 수수료·세금까지 뺀 금액입니다 (키움 잔고와 같은 방식).
          {isForeign && ' 원화 손익은 산 날과 지금의 환율 차이도 포함합니다.'}
        </span>
      </Tile>
      <Tile label="평균매수가">
        <Value>{stock.quantity > 0 ? formatPrice(stock.averagePrice, stock.currency) : '-'}</Value>
      </Tile>
      <Tile label="현재가">
        <Value>{stock.currentPrice !== undefined ? formatPrice(stock.currentPrice, stock.currency) : '-'}</Value>
        {/* 자동 시세면 "전일 종가 · 12월 18일 기준", 직접 입력이면 입력한 시각 (결정 D37) */}
        {stock.priceDate ? (
          // break-keep: 한글 단어 중간("입/력")에서 줄을 바꾸지 않는다 (CSS word-break: keep-all)
          <span className="text-xs break-keep text-muted-foreground">{priceBasisLabel(stock)}</span>
        ) : (
          stock.priceUpdatedAt && (
            <span className="text-xs break-keep text-muted-foreground">직접 입력 · {formatPriceTime(stock.priceUpdatedAt)}</span>
          )
        )}
      </Tile>
      <Tile label="매입금액">
        <Value>{formatMoney(stock.costBasis)}</Value>
      </Tile>
      <Tile label="실현손익">
        <MoneyText amount={stock.realizedProfit} tone="profit" className="text-xl font-bold tracking-tight [overflow-wrap:anywhere]" />
      </Tile>
      {isForeign && (
        <Tile label={`환율 (1 ${stock.currency} = ? 원)`}>
          <span className="flex flex-col text-sm tabular-nums">
            <span>
              매입 <span className="font-semibold">{stock.averageExchangeRate !== undefined ? formatExchangeRate(stock.averageExchangeRate) : '-'}</span>
            </span>
            <span>
              지금 <span className="font-semibold">{stock.currentExchangeRate !== undefined ? formatExchangeRate(stock.currentExchangeRate) : '-'}</span>
            </span>
            {/* 지금 환율이 자동(수출입은행 매매기준율)이면 고시일, 아니면 직접 입력 (결정 D37) */}
            {stock.currentExchangeRate !== undefined && (
              <span className="text-xs break-keep text-muted-foreground">
                {stock.exchangeRateDate ? `${formatMonthDay(stock.exchangeRateDate)} 기준 매매기준율` : '직접 입력'}
              </span>
            )}
          </span>
        </Tile>
      )}
      {/* 원화 종목은 타일이 홀수(5개)라 마지막 배당 타일을 2칸으로 채운다 */}
      <Tile label="배당 (세후)" className={isForeign ? undefined : 'col-span-2'}>
        <Value>{formatMoney(stock.dividendIncome)}</Value>
      </Tile>
    </div>
  )
}

function Tile({ label, className, children }: { label: string; className?: string; children: ReactNode }) {
  return (
    <Card className={className}>
      <CardContent className="flex flex-col gap-1">
        <span className="text-sm font-medium text-muted-foreground">{label}</span>
        {children}
      </CardContent>
    </Card>
  )
}

function Value({ children }: { children: ReactNode }) {
  return <span className="text-xl font-bold tracking-tight tabular-nums [overflow-wrap:anywhere]">{children}</span>
}

// 현재가를 입력한 시각. Backend는 UTC로 보내고, new Date가 브라우저 시간대(한국)로 바꿔 준다 → "12월 18일 14:05"
const priceTimeFormatter = new Intl.DateTimeFormat('ko-KR', { month: 'long', day: 'numeric', hour: '2-digit', minute: '2-digit' })
function formatPriceTime(iso: string): string {
  return priceTimeFormatter.format(new Date(iso))
}

// 거래 종류별 아이콘·색. 매수·매도는 수입·지출이 아니라 돈을 옮기는 것이라 income/expense 대신 chart 색 (design-system.md, 결정 D24와 같음)
const TRADE_STYLES: Record<StockTradeType, { icon: LucideIcon; tone: Tone }> = {
  Buy: { icon: ArrowDownLeft, tone: 'blue' },
  Sell: { icon: ArrowUpRight, tone: 'orange' },
  Dividend: { icon: Gift, tone: 'green' },
}

// 거래 한 줄. 누르면 수정 팝업
function TradeRow({ trade, currency, onClick }: { trade: StockTrade; currency: string; onClick: () => void }) {
  const { icon: Icon, tone } = TRADE_STYLES[trade.type]
  const isForeign = currency !== 'KRW'
  const ledgerText = trade.categoryName ? `가계부 수입 · ${trade.categoryName}` : '가계부에 기록 안 함'
  // 외화 배당은 받은 외화 금액(세전)도 보여준다. 원화 종목은 오른쪽 예수금 금액과 같아서 생략
  const detail =
    trade.type === 'Dividend'
      ? isForeign
        ? `${formatPrice(trade.amount, currency)} · ${ledgerText}`
        : ledgerText
      : `${formatQuantity(trade.quantity)} × ${formatPrice(trade.price, currency)}`
  // 외화 거래는 적용 환율을 같이 보여준다 (예수금 원화 금액의 근거)
  const rateText = trade.exchangeRate !== undefined ? `환율 ${formatExchangeRate(trade.exchangeRate)}` : undefined

  return (
    <button
      type="button"
      onClick={onClick}
      className="flex w-full cursor-pointer items-center gap-3 px-4 py-3 text-left transition-colors hover:bg-primary/5 focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none focus-visible:ring-inset"
    >
      <span aria-hidden="true" className={cn('flex size-10 shrink-0 items-center justify-center rounded-xl', TONE_CLASSES[tone])}>
        <Icon className="size-5" />
      </span>
      <span className="flex min-w-0 flex-1 flex-col">
        <span className="font-semibold">
          {TRADE_TYPE_LABELS[trade.type]}
          <span className="ml-2 text-sm font-normal text-muted-foreground">{formatDate(trade.date)}</span>
        </span>
        {/* 모바일 폭에서 잘리지 않도록 환율은 줄을 나눠 따로 보여준다 */}
        <span className="truncate text-sm text-muted-foreground">{detail}</span>
        {rateText && <span className="truncate text-xs text-muted-foreground">{rateText}</span>}
        {trade.memo && <span className="truncate text-xs text-muted-foreground">{trade.memo}</span>}
      </span>
      {/* 예수금이 바뀐 금액: 매수는 -, 매도·배당은 +. 수입·지출이 아니라 부호만 (색 없음) */}
      <span className="flex shrink-0 flex-col items-end">
        <MoneyText amount={trade.netAmount} signed className="font-semibold" />
        <span className="text-xs text-muted-foreground">예수금</span>
      </span>
      <ChevronRight aria-hidden="true" className="size-4 shrink-0 text-muted-foreground" />
    </button>
  )
}

export default StockDetailPage
