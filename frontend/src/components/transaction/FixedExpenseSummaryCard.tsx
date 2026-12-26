import { useQuery } from '@tanstack/react-query'
import { ChevronRight, Repeat } from 'lucide-react'
import { Link } from 'react-router'
import MoneyText from '@/components/common/MoneyText'
import { Card, CardContent } from '@/components/ui/card'
import { TONE_CLASSES } from '@/lib/tones'
import { cn } from '@/lib/utils'
import { getUpcomingFixedExpenses, upcomingFixedExpensesQueryKey } from '@/services/fixedExpenseService'
import { formatShortDate } from '@/utils/format'

// 대시보드 고정 지출 카드: 이번 달 남은 금액 + 다가오는 결제 (결정 D40). 누르면 가계부의 고정지출 탭으로 간다.
// 기간을 받지 않는다: "앞으로 나갈 돈"이라 대시보드에서 고른 기간과 상관없다 (InvestmentSummaryCard와 같은 방식)
function FixedExpenseSummaryCard() {
  const upcomingQuery = useQuery({ queryKey: upcomingFixedExpensesQueryKey, queryFn: getUpcomingFixedExpenses })
  const data = upcomingQuery.data

  // 진행 중인 고정 지출이 없으면 카드를 보이지 않는다
  if (data !== undefined && data.upcoming.length === 0) return null

  return (
    <Link
      to="/transactions?tab=fixed"
      className="block rounded-xl focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none"
    >
      <Card className="transition-colors hover:bg-accent/40">
        <CardContent className="flex items-center gap-3">
          <span aria-hidden="true" className={cn('flex size-10 shrink-0 items-center justify-center rounded-xl', TONE_CLASSES.primary)}>
            <Repeat className="size-5" />
          </span>
          {upcomingQuery.error ? (
            <p role="alert" className="flex-1 text-sm text-destructive">
              {upcomingQuery.error.message}
            </p>
          ) : data === undefined ? (
            <p className="flex-1 text-sm text-muted-foreground">고정 지출 불러오는 중...</p>
          ) : (
            // 모바일: 위아래 / sm 이상: 왼쪽 남은 금액, 오른쪽 다가오는 결제
            <div className="flex min-w-0 flex-1 flex-col gap-2 sm:flex-row sm:items-center sm:justify-between sm:gap-6">
              <div className="flex min-w-0 flex-col">
                <span className="text-sm font-medium text-muted-foreground">이번 달 남은 고정 지출</span>
                {data.remainingCount === 0 ? (
                  <span className="text-lg font-bold tracking-tight">모두 기록했습니다</span>
                ) : (
                  <span className="flex flex-wrap items-baseline gap-x-2">
                    <MoneyText amount={data.remainingTotal} className="text-xl font-bold tracking-tight [overflow-wrap:anywhere]" />
                    <span className="text-sm text-muted-foreground">{data.remainingCount}건</span>
                  </span>
                )}
              </div>
              {/* 같은 항목이 두 번 나올 수 있어(말일 결제가 밀린 달) key에 날짜도 넣는다 */}
              <ul aria-label="다가오는 결제" className="flex min-w-0 flex-col gap-1 text-sm text-muted-foreground sm:max-w-[60%]">
                {data.upcoming.map((payment) => (
                  <li key={`${payment.fixedExpenseId}-${payment.date}`} className="flex items-center gap-2 sm:gap-3">
                    <span className="w-10 shrink-0 tabular-nums">{formatShortDate(payment.date)}</span>
                    <span className="min-w-0 flex-1 truncate">{payment.name}</span>
                    <MoneyText amount={payment.amount} className="shrink-0 font-semibold text-foreground" />
                  </li>
                ))}
              </ul>
            </div>
          )}
          <ChevronRight aria-hidden="true" className="size-5 shrink-0 text-muted-foreground" />
        </CardContent>
      </Card>
    </Link>
  )
}

export default FixedExpenseSummaryCard
