import { ChevronRight } from 'lucide-react'
import { Link } from 'react-router'
import MoneyText from '@/components/common/MoneyText'
import { Card, CardHeader, CardTitle } from '@/components/ui/card'
import { profitClass } from '@/lib/tones'
import { cn } from '@/lib/utils'
import type { Stock } from '@/types/stock'
import { formatPercent, formatQuantity } from '@/utils/format'
import { priceBasisLabel } from '@/utils/priceBasis'

interface StockListCardProps {
  title: string
  stocks: Stock[]
}

// 종목 목록 카드 (보유 중 / 다 판 종목). 줄을 누르면 종목 상세로 간다
function StockListCard({ title, stocks }: StockListCardProps) {
  return (
    <Card className="gap-0 py-0">
      {/* 머리글 띠: AccountListCard와 같은 모양 */}
      <CardHeader className="border-b bg-primary/10 py-3">
        <CardTitle className="text-base font-semibold">
          {title} <span className="text-primary">{stocks.length}</span>
        </CardTitle>
      </CardHeader>
      <ul className="divide-y">
        {stocks.map((stock) => (
          <li key={stock.id}>
            <Link
              to={`/investments/${stock.id}`}
              className="flex items-center gap-3 px-4 py-3.5 transition-colors hover:bg-primary/5 focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none focus-visible:ring-inset"
            >
              {/* 모바일: 이름 아래에 금액 / sm 이상: 오른쪽 끝에 금액 (AccountListCard와 같은 배치) */}
              <span className="flex min-w-0 flex-1 flex-col gap-1 sm:flex-row sm:items-center sm:justify-between sm:gap-4">
                <span className="flex min-w-0 flex-col">
                  <span className="truncate font-semibold">{stock.name}</span>
                  <span className="truncate text-sm text-muted-foreground">
                    {stock.accountName}
                    {stock.currency !== 'KRW' && ` · ${stock.currency}`}
                    {stock.quantity > 0 && ` · ${formatQuantity(stock.quantity)}`}
                  </span>
                  {/* 보유 중인 종목만: 현재가가 자동 시세(언제 기준)인지 직접 입력인지 (결정 D37) */}
                  {stock.quantity > 0 && priceBasisLabel(stock) && (
                    <span className="truncate text-xs text-muted-foreground">{priceBasisLabel(stock)}</span>
                  )}
                </span>
                <StockAmounts stock={stock} />
              </span>
              <ChevronRight aria-hidden="true" className="size-5 shrink-0 text-muted-foreground" />
            </Link>
          </li>
        ))}
      </ul>
    </Card>
  )
}

// 오른쪽 금액 두 줄
// - 보유 중: 평가금액 + 평가손익(수익률). 현재가가 없으면 매입금액 + "현재가 없음"
// - 다 판 종목: 실현손익 + 배당
function StockAmounts({ stock }: { stock: Stock }) {
  const amountClass = 'text-lg font-bold tracking-tight [overflow-wrap:anywhere]'

  if (stock.quantity === 0) {
    return (
      <span className="flex flex-col sm:items-end">
        <MoneyText amount={stock.realizedProfit} tone="profit" className={amountClass} />
        <span className="text-sm text-muted-foreground">실현손익</span>
      </span>
    )
  }

  // !== undefined: 0원도 값이 있는 것이라 truthy 검사(if (x)) 대신 정확히 비교한다
  if (stock.marketValue === undefined || stock.unrealizedProfit === undefined) {
    return (
      <span className="flex flex-col sm:items-end">
        <MoneyText amount={stock.costBasis} className={amountClass} />
        <span className="text-sm text-muted-foreground">매입금액 · 현재가 없음</span>
      </span>
    )
  }

  return (
    <span className="flex flex-col sm:items-end">
      <MoneyText amount={stock.marketValue} className={amountClass} />
      {/* 손익은 색과 함께 +/- 부호를 붙인다 (색만으로 구분하지 않는다, design-system.md) */}
      <span className="flex items-baseline gap-1.5 text-sm">
        <MoneyText amount={stock.unrealizedProfit} tone="profit" className="font-medium" />
        {stock.returnRate !== undefined && (
          <span className={cn('tabular-nums', profitClass(stock.returnRate))}>({formatPercent(stock.returnRate)})</span>
        )}
      </span>
    </span>
  )
}

export default StockListCard
