import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { ChevronRight, PiggyBank } from 'lucide-react'
import { Link } from 'react-router'
import MoneyText from '@/components/common/MoneyText'
import { Card, CardContent } from '@/components/ui/card'
import { TONE_CLASSES } from '@/lib/tones'
import { cn } from '@/lib/utils'
import { getSavingsSummary, savingsSummaryQueryKey } from '@/services/savingService'
import type { Period } from '@/utils/period'

// 대시보드 저금 카드: 전체 저금 + 고른 기간에 저금한 돈. 누르면 저금 화면으로 간다.
// 데이터를 이 카드가 직접 불러온다 (통계 위젯과 같은 방식). 저금을 못 불러와도 대시보드의 나머지는 그대로 보인다.
function SavingsSummaryCard({ period }: { period: Period }) {
  const summaryQuery = useQuery({
    queryKey: savingsSummaryQueryKey(period.from, period.to),
    queryFn: () => getSavingsSummary(period.from, period.to),
    placeholderData: keepPreviousData,
  })
  const summary = summaryQuery.data

  return (
    <Link
      to="/savings"
      className="block rounded-xl focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none"
    >
      <Card className="transition-colors hover:bg-accent/40">
        <CardContent className={cn('flex items-center gap-3', summaryQuery.isPlaceholderData && 'opacity-60')}>
          <span aria-hidden="true" className={cn('flex size-10 shrink-0 items-center justify-center rounded-xl', TONE_CLASSES.primary)}>
            <PiggyBank className="size-5" />
          </span>
          {summaryQuery.error ? (
            <p role="alert" className="flex-1 text-sm text-destructive">
              {summaryQuery.error.message}
            </p>
          ) : summary === undefined ? (
            <p className="flex-1 text-sm text-muted-foreground">저금 불러오는 중...</p>
          ) : (
            // 모바일: 위아래 두 줄 / sm 이상: 왼쪽 전체 저금, 오른쪽 이번 기간 저금
            <div className="flex min-w-0 flex-1 flex-col gap-1 sm:flex-row sm:items-center sm:justify-between sm:gap-4">
              <div className="flex min-w-0 flex-col">
                <span className="text-sm font-medium text-muted-foreground">전체 저금</span>
                <MoneyText amount={summary.totalBalance} className="text-xl font-bold tracking-tight [overflow-wrap:anywhere]" />
              </div>
              <span className="text-sm text-muted-foreground">
                이번 기간 저금 <MoneyText amount={summary.netSaved} signed className="font-semibold text-foreground" />
              </span>
            </div>
          )}
          <ChevronRight aria-hidden="true" className="size-5 shrink-0 text-muted-foreground" />
        </CardContent>
      </Card>
    </Link>
  )
}

export default SavingsSummaryCard
