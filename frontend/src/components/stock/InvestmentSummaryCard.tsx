import { useQuery } from '@tanstack/react-query'
import { CandlestickChart, ChevronRight } from 'lucide-react'
import { Link } from 'react-router'
import MoneyText from '@/components/common/MoneyText'
import { Card, CardContent } from '@/components/ui/card'
import { profitClass, TONE_CLASSES } from '@/lib/tones'
import { cn } from '@/lib/utils'
import { getStockSummary, stockSummaryQueryKey } from '@/services/stockService'
import { formatPercent } from '@/utils/format'

// 대시보드 투자 카드: 주식 평가금액 + 평가손익(수익률). 누르면 투자 화면으로 간다 (SavingsSummaryCard와 같은 모양).
// 기간을 받지 않는다: 평가금액은 "지금" 값이라 대시보드에서 고른 기간과 상관없다.
// 투자 화면과 같은 queryKey라 거래를 바꾸면 ['stocks'] invalidate로 이 카드도 새로 불러온다.
function InvestmentSummaryCard() {
  const summaryQuery = useQuery({ queryKey: stockSummaryQueryKey, queryFn: getStockSummary })
  const summary = summaryQuery.data

  // 주식을 쓰지 않는 사용자에게는 카드를 보이지 않는다 (보유도, 판 기록도, 배당도 없으면).
  // 투자 화면은 자산 화면의 "주식" 칸과 PC 메뉴에서 들어갈 수 있다
  const isEmpty =
    summary !== undefined && summary.costBasis === 0 && summary.realizedProfit === 0 && summary.dividendIncome === 0
  if (isEmpty) return null

  return (
    <Link
      to="/investments"
      className="block rounded-xl focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none"
    >
      <Card className="transition-colors hover:bg-accent/40">
        <CardContent className="flex items-center gap-3">
          <span aria-hidden="true" className={cn('flex size-10 shrink-0 items-center justify-center rounded-xl', TONE_CLASSES.pink)}>
            <CandlestickChart className="size-5" />
          </span>
          {summaryQuery.error ? (
            <p role="alert" className="flex-1 text-sm text-destructive">
              {summaryQuery.error.message}
            </p>
          ) : summary === undefined ? (
            <p className="flex-1 text-sm text-muted-foreground">투자 불러오는 중...</p>
          ) : (
            <div className="flex min-w-0 flex-1 flex-col gap-1 sm:flex-row sm:items-center sm:justify-between sm:gap-4">
              <div className="flex min-w-0 flex-col">
                <span className="text-sm font-medium text-muted-foreground">주식 평가금액</span>
                <MoneyText amount={summary.marketValue} className="text-xl font-bold tracking-tight [overflow-wrap:anywhere]" />
              </div>
              <span className="text-sm text-muted-foreground">
                평가손익 <MoneyText amount={summary.unrealizedProfit} tone="profit" className="font-semibold" />
                {summary.returnRate !== undefined && (
                  <span className={cn('ml-1 tabular-nums', profitClass(summary.returnRate))}>
                    ({formatPercent(summary.returnRate)})
                  </span>
                )}
              </span>
            </div>
          )}
          <ChevronRight aria-hidden="true" className="size-5 shrink-0 text-muted-foreground" />
        </CardContent>
      </Card>
    </Link>
  )
}

export default InvestmentSummaryCard
