import { useState, type ReactNode } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { BadgeDollarSign, CandlestickChart, ChartLine, Coins, Landmark, Plus, type LucideIcon } from 'lucide-react'
import { Link, useNavigate } from 'react-router'
import MoneyText from '@/components/common/MoneyText'
import MarketDataFooter from '@/components/stock/MarketDataFooter'
import StockFormDialog from '@/components/stock/StockFormDialog'
import StockListCard from '@/components/stock/StockListCard'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { profitClass, TONE_CLASSES, type Tone } from '@/lib/tones'
import { cn } from '@/lib/utils'
import { accountsQueryKey, getAccounts } from '@/services/assetService'
import { addStock, getStocks, getStockSummary, stocksQueryKey, stockSummaryQueryKey } from '@/services/stockService'
import type { StockInput } from '@/types/stock'
import { formatPercent } from '@/utils/format'

// 투자 화면 (결정 D31): 합계(평가금액·손익) + 보유 종목 목록 + 종목 등록 + 시세 출처 (결정 D37)
function InvestmentsPage() {
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const stocksQuery = useQuery({ queryKey: stocksQueryKey, queryFn: getStocks })
  const summaryQuery = useQuery({ queryKey: stockSummaryQueryKey, queryFn: getStockSummary })
  // 종목을 등록할 증권 계좌 목록. 자산 화면과 같은 queryKey라 캐시를 같이 쓴다
  const accountsQuery = useQuery({ queryKey: accountsQueryKey, queryFn: getAccounts })
  const [isFormOpen, setIsFormOpen] = useState(false)

  async function handleAdd(input: StockInput) {
    const stock = await addStock(input)
    setIsFormOpen(false)
    // ['stocks'] 아래(목록·합계·상세)를 모두 다시 불러오게 표시한다
    await queryClient.invalidateQueries({ queryKey: stocksQueryKey })
    // 등록한 종목으로 바로 가서 첫 매수를 입력하게 한다
    navigate(`/investments/${stock.id}`)
  }

  const loadError = stocksQuery.error ?? summaryQuery.error ?? accountsQuery.error
  if (loadError) {
    return (
      <p role="alert" className="text-destructive">
        {loadError.message}
      </p>
    )
  }

  const stocks = stocksQuery.data
  const summary = summaryQuery.data
  const accounts = accountsQuery.data
  if (stocks === undefined || summary === undefined || accounts === undefined) {
    return <p className="text-muted-foreground">불러오는 중...</p>
  }

  // 새 종목은 사용 중인 증권 계좌에만 넣을 수 있다 (Backend 규칙)
  const brokerageAccounts = accounts.filter((a) => a.type === 'Brokerage' && a.isActive)
  const holdings = stocks.filter((s) => s.quantity > 0)
  // 다 판 종목, 그리고 아직 매수를 입력하지 않은 새 종목 (둘 다 보유수량 0)
  const others = stocks.filter((s) => s.quantity === 0)

  return (
    <div className="flex flex-col gap-6">
      <div className="flex items-center justify-between gap-4">
        <h1 className="text-2xl font-bold">투자</h1>
        {brokerageAccounts.length > 0 && (
          <Button onClick={() => setIsFormOpen(true)}>
            <Plus />
            종목 등록
          </Button>
        )}
      </div>

      {/* 대표 카드: 자산 화면 총자산과 같은 모양 (화면마다 가장 중요한 숫자 하나, design-system.md) */}
      <Card className="bg-primary text-primary-foreground ring-0 dark:bg-primary/20 dark:text-foreground dark:ring-1 dark:ring-primary/30">
        <CardHeader>
          <CardDescription className="flex items-center gap-1.5 font-medium text-primary-foreground dark:text-foreground">
            <CandlestickChart className="size-4" aria-hidden="true" />
            평가금액
          </CardDescription>
          <CardTitle className="text-3xl font-bold tracking-tight [overflow-wrap:anywhere] sm:text-4xl">
            <MoneyText amount={summary.marketValue} />
          </CardTitle>
        </CardHeader>
        <CardContent className="text-sm">
          보유 종목 {holdings.length}개
          {summary.unpricedCount > 0 && ` · 현재가가 없는 ${summary.unpricedCount}개는 매입금액으로 셌습니다`}
        </CardContent>
      </Card>

      {/* 정보 타일 4개. 모바일 2칸, lg 4칸. 손익은 대표 카드(포인트 색 바탕)에 두면 빨강·파랑이 묻혀서 타일로 뺀다 */}
      <div className="grid grid-cols-2 gap-4 lg:grid-cols-4">
        <InfoTile icon={ChartLine} tone="pink" label="평가손익">
          <MoneyText amount={summary.unrealizedProfit} tone="profit" className={TILE_VALUE} />
          {summary.returnRate !== undefined && (
            <span className={cn('text-sm tabular-nums', profitClass(summary.returnRate))}>
              {formatPercent(summary.returnRate)}
            </span>
          )}
        </InfoTile>
        <InfoTile icon={Coins} tone="blue" label="매입금액">
          <MoneyText amount={summary.costBasis} className={TILE_VALUE} />
        </InfoTile>
        <InfoTile icon={BadgeDollarSign} tone="orange" label="실현손익">
          <MoneyText amount={summary.realizedProfit} tone="profit" className={TILE_VALUE} />
        </InfoTile>
        <InfoTile icon={Landmark} tone="green" label="배당 (세후)">
          <MoneyText amount={summary.dividendIncome} className={TILE_VALUE} />
        </InfoTile>
      </div>

      {stocks.length === 0 ? (
        <EmptyState hasAccount={brokerageAccounts.length > 0} onAdd={() => setIsFormOpen(true)} />
      ) : (
        <>
          {holdings.length > 0 && <StockListCard title="보유 종목" stocks={holdings} />}
          {others.length > 0 && <StockListCard title="보유 수량 없음" stocks={others} />}
        </>
      )}

      <MarketDataFooter />

      <StockFormDialog
        open={isFormOpen}
        onOpenChange={setIsFormOpen}
        stock={null}
        accounts={brokerageAccounts}
        hasTrades={false}
        onSubmit={handleAdd}
        onDelete={async () => {}}
      />
    </div>
  )
}

const TILE_VALUE = 'text-xl font-bold tracking-tight [overflow-wrap:anywhere] sm:text-2xl'

// 정보 타일: 색 아이콘 배지 + 이름 + 큰 값 (design-system.md "정보 타일")
function InfoTile({ icon: Icon, tone, label, children }: { icon: LucideIcon; tone: Tone; label: string; children: ReactNode }) {
  return (
    <Card>
      <CardContent className="flex flex-col gap-2">
        <span className="flex items-center gap-2 text-sm font-medium text-muted-foreground">
          <span aria-hidden="true" className={cn('flex size-8 shrink-0 items-center justify-center rounded-lg', TONE_CLASSES[tone])}>
            <Icon className="size-4" />
          </span>
          {label}
        </span>
        <span className="flex flex-col">{children}</span>
      </CardContent>
    </Card>
  )
}

// 종목이 하나도 없을 때. 증권 계좌가 없으면 계좌부터 만들게 자산 화면으로 안내한다
function EmptyState({ hasAccount, onAdd }: { hasAccount: boolean; onAdd: () => void }) {
  return (
    <Card className="items-center gap-3 px-4 py-10 text-center text-sm text-muted-foreground">
      <CandlestickChart className="size-8 text-muted-foreground/60" aria-hidden="true" />
      {hasAccount ? (
        <>
          등록된 종목이 없습니다. 가진 종목을 등록하고 매수 기록을 넣어 보세요.
          <Button variant="outline" onClick={onAdd}>
            <Plus />
            종목 등록
          </Button>
        </>
      ) : (
        <>
          종목을 등록하려면 증권 계좌가 필요합니다. 자산 화면에서 "증권" 종류로 계좌를 등록하세요.
          <Button variant="outline" asChild>
            <Link to="/assets">
              <Landmark />
              자산 화면으로
            </Link>
          </Button>
        </>
      )}
    </Card>
  )
}

export default InvestmentsPage
