import { useState } from 'react'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { ArrowDownLeft, ArrowUpRight, Wallet, type LucideIcon } from 'lucide-react'
import { Link } from 'react-router'
import MoneyText from '@/components/common/MoneyText'
import PeriodPicker from '@/components/common/PeriodPicker'
import SavingsSummaryCard from '@/components/saving/SavingsSummaryCard'
import InvestmentSummaryCard from '@/components/stock/InvestmentSummaryCard'
import TransactionRow from '@/components/transaction/TransactionRow'
import CategoryDonutWidget from '@/components/statistics/CategoryDonutWidget'
import MonthlyTotalsWidget from '@/components/statistics/MonthlyTotalsWidget'
import { Button } from '@/components/ui/button'
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { cn } from '@/lib/utils'
import { dashboardQueryKey, getDashboardSummary } from '@/services/dashboardService'
import { getPeriodSummary, periodSummaryQueryKey } from '@/services/statisticsService'
import { formatDate } from '@/utils/format'
import { formatPeriod, getPeriod } from '@/utils/period'
import { getToday } from '@/utils/yearMonth'

function DashboardPage() {
  // 고른 기간. 처음엔 이번 달. 화면마다 따로 가진다 (통계 화면과 공유하지 않음)
  // useState(() => ...): 처음 한 번만 계산한다 (다시 그릴 때마다 getPeriod를 부르지 않게)
  const [period, setPeriod] = useState(() => getPeriod('month', getToday()))

  // [useQuery] 데이터 불러오기 (설명은 lib/queryClient.ts, SettingsPage 참고)
  // 거래를 바꾸면 가계부 화면이 ['transactions']를 invalidate → 이름표가 그 아래인 두 데이터도 다시 불러온다.
  // 최근 거래: 기간과 상관없이 최신 5건
  const dashboardQuery = useQuery({
    queryKey: dashboardQueryKey,
    queryFn: getDashboardSummary,
  })
  // 기간 요약: 이름표에 from, to가 있어서 기간을 바꾸면 새로 불러온다.
  // placeholderData: keepPreviousData → 새 기간을 불러오는 동안 이전 기간 숫자를 그대로 보여준다
  //   (없으면 기간을 바꿀 때마다 "불러오는 중..."으로 화면이 깜빡인다)
  const summaryQuery = useQuery({
    queryKey: periodSummaryQueryKey(period.from, period.to),
    queryFn: () => getPeriodSummary(period.from, period.to),
    placeholderData: keepPreviousData,
  })

  const dashboard = dashboardQuery.data
  const summary = summaryQuery.data

  // 불러오기 실패 (서버 꺼짐 등). ?? : 앞의 값이 null/undefined면 뒤의 값
  const loadError = dashboardQuery.error ?? summaryQuery.error
  if (loadError) {
    return (
      <p role="alert" className="text-destructive">
        {loadError.message}
      </p>
    )
  }

  // 조기 반환: 데이터가 오기 전(undefined)이면 로딩 문구.
  // 이 if 아래에서는 TypeScript가 둘 다 undefined가 아니라고 인식한다 (타입 좁히기).
  if (dashboard === undefined || summary === undefined) {
    return <p className="text-muted-foreground">불러오는 중...</p>
  }

  return (
    <div className="flex flex-col gap-6">
      {/* 머리글: PC에서는 제목 왼쪽, 기간 선택 오른쪽 / 모바일에서는 위아래로 쌓는다 */}
      <div className="flex flex-col gap-4 lg:flex-row lg:items-end lg:justify-between">
        <div>
          <h1 className="text-2xl font-bold tracking-tight">대시보드</h1>
          <p className="mt-1 text-sm text-muted-foreground">{formatPeriod(period)}의 돈 흐름</p>
        </div>
        <PeriodPicker value={period} onChange={setPeriod} />
      </div>

      {/* [Bento 격자] 크기가 다른 카드를 격자로 배치한다 (docs/design-system.md).
          모바일 1열 → sm(640px) 2열 → lg(1024px) 4열. 대표 카드는 col-span-2로 두 칸을 차지한다.
          isPlaceholderData: 지금 보이는 숫자가 이전 기간 것(새 기간 불러오는 중)이면 흐리게 */}
      <div
        className={cn(
          'grid grid-cols-2 gap-4 transition-opacity lg:grid-cols-4',
          summaryQuery.isPlaceholderData && 'opacity-60',
        )}
      >
        {/* 대표 카드: 화면에서 가장 중요한 숫자(총자산)를 primary 바탕에 크게 보여준다.
            한 화면에 진하게 칠한 강조는 이것 하나만 둔다 (시선이 한 곳에 모이도록) */}
        {/* 다크 모드에서는 밝은 파랑 덩어리가 너무 튀어서, 파랑을 20%만 깐 어두운 카드 + 일반 글자색으로 바꾼다 */}
        <Card className="col-span-2 bg-primary text-primary-foreground ring-0 dark:bg-primary/20 dark:text-foreground dark:ring-1 dark:ring-primary/30">
          <CardHeader>
            {/* 가계부 기준: 기간 마지막 날까지 모든 거래의 수입 − 지출 (결정 D17) */}
            <CardDescription className="flex items-center gap-1.5 font-medium text-primary-foreground dark:text-foreground">
              <Wallet className="size-4" aria-hidden="true" />
              총자산 (가계부 기준)
            </CardDescription>
            <CardTitle className="text-3xl font-bold tracking-tight sm:text-4xl">
              <MoneyText amount={summary.totalAssets} />
            </CardTitle>
          </CardHeader>
          <CardContent className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1 text-sm">
            <span>
              {/* 기간 합계(수입 − 지출). 색 없이 부호만: 파란 바탕 위에서 초록·빨강은 잘 안 보인다 */}
              이번 기간 합계 <MoneyText amount={summary.balance} signed className="font-semibold" />
            </span>
            <span>{formatDate(summary.to)} 기준</span>
          </CardContent>
        </Card>

        <StatCard label="수입" icon={ArrowDownLeft} tone="income" amount={summary.income} />
        <StatCard label="지출" icon={ArrowUpRight} tone="expense" amount={summary.expense} />
      </div>

      <SavingsSummaryCard period={period} />
      {/* 주식이 없으면 그리지 않는다 (InvestmentSummaryCard 설명 참고) */}
      <InvestmentSummaryCard />

      <div className="grid min-w-0 gap-4 lg:grid-cols-2">
        <CategoryDonutWidget period={period} />
        <MonthlyTotalsWidget period={period} />
      </div>

      <Card className="gap-0 pb-0">
        {/* CardAction: 카드 제목 줄의 오른쪽 끝 자리 (shadcn Card 구성 요소) */}
        <CardHeader className="border-b pb-4">
          <CardTitle className="text-base font-semibold">최근 거래</CardTitle>
          {/* 계좌 기준 총자산은 계좌 기능(Phase 8)이 생기면 위 카드에 추가한다 (결정 D16, D17) */}
          <CardAction>
            <Button variant="link" size="sm" className="h-auto p-0" asChild>
              <Link to="/transactions">전체 보기</Link>
            </Button>
          </CardAction>
        </CardHeader>
        {dashboard.recentTransactions.length === 0 ? (
          <p className="px-6 py-8 text-center text-sm text-muted-foreground">거래 내역이 없습니다.</p>
        ) : (
          <ul className="divide-y">
            {dashboard.recentTransactions.map((t) => (
              <li key={t.id}>
                <TransactionRow transaction={t} showDate />
              </li>
            ))}
          </ul>
        )}
      </Card>
    </div>
  )
}

// 수입·지출 카드. 같은 모양이 두 번 나와서 작은 컴포넌트로 뺐다 (이 파일 안에서만 쓴다).
// icon: LucideIcon 타입 = lucide 아이콘 컴포넌트 자체를 값으로 받는다. 받은 쪽에서 <Icon />으로 그린다.
//   C#으로 치면 Type을 넘겨서 안에서 인스턴스를 만드는 것과 비슷하다.
function StatCard({
  label,
  icon: Icon,
  tone,
  amount,
}: {
  label: string
  icon: LucideIcon
  tone: 'income' | 'expense'
  amount: number
}) {
  return (
    <Card>
      <CardHeader>
        <CardDescription className="flex items-center gap-2 font-medium">
          {/* 아이콘 배지: 수입/지출 색을 10%만 깐 동그라미. 색 + 아이콘 + 글자로 함께 구분한다 (색만으로 구분하지 않기) */}
          <span
            aria-hidden="true"
            className={cn(
              'flex size-7 items-center justify-center rounded-full',
              tone === 'income' ? 'bg-income/10 text-income' : 'bg-expense/10 text-expense',
            )}
          >
            <Icon className="size-4" />
          </span>
          {label}
        </CardDescription>
        {/* 모바일에서도 2열이라 카드가 좁다: 기본 text-base → sm부터 text-lg → xl(1280px)에서 text-2xl.
            [overflow-wrap:anywhere]: "1,234,567,890"처럼 띄어쓰기 없는 긴 숫자는 break-words로는 줄이 안 바뀌어
            카드 밖으로 넘친다. anywhere는 정말 들어갈 자리가 없을 때만 글자 사이에서 줄을 바꿔 잘림을 막는다 */}
        <CardTitle className="mt-2 text-base font-bold tracking-tight [overflow-wrap:anywhere] sm:text-lg xl:text-2xl">
          <MoneyText amount={amount} tone={tone} />
        </CardTitle>
      </CardHeader>
    </Card>
  )
}

export default DashboardPage
