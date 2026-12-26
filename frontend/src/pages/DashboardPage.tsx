import { useState } from 'react'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { ArrowDownLeft, ArrowUpRight, ChevronRight, Wallet, type LucideIcon } from 'lucide-react'
import { Link } from 'react-router'
import MoneyText from '@/components/common/MoneyText'
import PeriodPicker from '@/components/common/PeriodPicker'
import SavingsSummaryCard from '@/components/saving/SavingsSummaryCard'
import InvestmentSummaryCard from '@/components/stock/InvestmentSummaryCard'
import FixedExpenseSummaryCard from '@/components/transaction/FixedExpenseSummaryCard'
import TransactionRow from '@/components/transaction/TransactionRow'
import CategoryDonutWidget from '@/components/statistics/CategoryDonutWidget'
import MonthlyTotalsWidget from '@/components/statistics/MonthlyTotalsWidget'
import { Button } from '@/components/ui/button'
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { cn } from '@/lib/utils'
import { accountsQueryKey, assetSummaryQueryKey, getAccounts, getAssetSummary } from '@/services/assetService'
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

  // 계좌 기준 총자산 (결정 D17 ②, D36): 자산 화면과 같은 queryKey라 캐시를 같이 쓰고,
  // 계좌·거래·저금·주식을 바꾼 화면이 ['accounts']를 invalidate하면 여기도 새로 불러온다. 기간과 상관없는 "오늘" 값이다
  const assetSummaryQuery = useQuery({ queryKey: assetSummaryQueryKey, queryFn: getAssetSummary })
  // 계좌가 있는지 보려고 목록도 부른다 (잔액이 0원인 계좌만 있어도 "계좌 기준" 카드를 보여준다)
  const accountsQuery = useQuery({ queryKey: accountsQueryKey, queryFn: getAccounts })

  const dashboard = dashboardQuery.data
  const summary = summaryQuery.data
  const assetSummary = assetSummaryQuery.data
  const accounts = accountsQuery.data

  // 불러오기 실패 (서버 꺼짐 등). ?? : 앞의 값이 null/undefined면 뒤의 값
  // 계좌 쪽 실패는 여기 넣지 않는다: 대표 카드만 가계부 기준으로 돌아가고 나머지 대시보드는 그대로 보인다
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
  // 계좌 쪽은 "불러오는 중"일 때만 기다린다: 먼저 가계부 숫자를 크게 보여줬다가 계좌 숫자로 바뀌면 대표 숫자가 깜빡여서 헷갈린다.
  // 실패했으면(isError) 기다리지 않고 아래에서 가계부 기준 카드로 그린다
  const isAssetPending =
    (assetSummaryQuery.isPending && !assetSummaryQuery.isError) || (accountsQuery.isPending && !accountsQuery.isError)
  if (dashboard === undefined || summary === undefined || isAssetPending) {
    return <p className="text-muted-foreground">불러오는 중...</p>
  }

  // 계좌·저금·주식 중 하나라도 있으면 대표 숫자를 계좌 기준 총자산(자산 화면과 같은 값)으로 바꾼다 (결정 D36).
  // 하나도 없거나 계좌 쪽을 불러오지 못했으면 지금까지처럼 가계부 기준 총자산을 크게 보여준다
  const hasAssets =
    assetSummary !== undefined &&
    accounts !== undefined &&
    (accounts.length > 0 || assetSummary.savingTotal !== 0 || assetSummary.stockTotal !== 0)
  // 대표 숫자 아래 작은 나눔. 0원인 항목은 빼서 줄을 짧게 둔다
  // filter((part) => ...): 조건이 true인 것만 남긴 새 배열 (C# LINQ의 Where)
  const assetParts = assetSummary
    ? [
        { name: '계좌', amount: assetSummary.accountTotal },
        { name: '저금', amount: assetSummary.savingTotal },
        { name: '주식', amount: assetSummary.stockTotal },
      ].filter((part) => part.amount !== 0)
    : []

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
          {/* hasAssets가 true인 쪽에서는 assetSummary가 있다고 TypeScript가 안다 (const에 담은 조건도 타입 좁히기에 쓰인다) */}
          {hasAssets ? (
            <>
              {/* 계좌 기준: 계좌 잔액 + 저금 + 주식 평가금액 (결정 D17 ②, D30, D31). 기간과 상관없이 오늘 기준 */}
              <CardHeader>
                <CardDescription className="flex items-center gap-1.5 font-medium text-primary-foreground dark:text-foreground">
                  <Wallet className="size-4" aria-hidden="true" />
                  총자산 (오늘 기준)
                </CardDescription>
                <CardTitle className="text-3xl font-bold tracking-tight sm:text-4xl">
                  <MoneyText amount={assetSummary.totalAssets} />
                </CardTitle>
              </CardHeader>
              <CardContent className="flex flex-col gap-2 text-sm">
                <div className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1">
                  {/* 계좌·저금·주식 나눔. 색 없이 글자만: 파란 바탕 위에서는 색 글자가 잘 안 보인다 */}
                  <span className="flex flex-wrap gap-x-3 gap-y-1">
                    {assetParts.map((part) => (
                      <span key={part.name}>
                        {part.name} <MoneyText amount={part.amount} className="font-semibold" />
                      </span>
                    ))}
                  </span>
                  <Link to="/assets" className="inline-flex items-center font-medium underline-offset-4 hover:underline">
                    자산 보기
                    <ChevronRight className="size-4" aria-hidden="true" />
                  </Link>
                </div>
                {/* 가계부 기준 총자산(수입 − 지출 누적)도 남긴다. 계좌 기준과 숫자가 다른 이유가 보이도록 이름에 기준을 붙인다 */}
                {/* 위 숫자는 "오늘", 이 줄은 "고른 기간의 끝"까지라 날짜 대신 기간이라고 적는다 (날짜가 두 개 보이면 헷갈린다).
                    break-keep: 한국어를 낱말 중간에서 끊지 않는다 */}
                <div className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1 border-t border-primary-foreground/25 pt-2 break-keep opacity-90 dark:border-foreground/15">
                  <span>
                    가계부 기준 누적 <MoneyText amount={summary.totalAssets} className="font-semibold" /> (이번 기간 끝까지)
                  </span>
                  <span>
                    이번 기간 합계 <MoneyText amount={summary.balance} signed className="font-semibold" />
                  </span>
                </div>
              </CardContent>
            </>
          ) : (
            <>
              <CardHeader>
                {/* 가계부 기준: 기간 마지막 날까지 모든 거래의 수입 − 지출 (결정 D17). 계좌·저금·주식이 없을 때만 대표 숫자 */}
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
            </>
          )}
        </Card>

        <StatCard label="수입" icon={ArrowDownLeft} tone="income" amount={summary.income} />
        <StatCard label="지출" icon={ArrowUpRight} tone="expense" amount={summary.expense} />
      </div>

      <SavingsSummaryCard period={period} />
      {/* 주식이 없으면 그리지 않는다 (InvestmentSummaryCard 설명 참고) */}
      <InvestmentSummaryCard />
      {/* 고정 지출이 없으면 그리지 않는다 */}
      <FixedExpenseSummaryCard />

      <div className="grid min-w-0 gap-4 lg:grid-cols-2">
        <CategoryDonutWidget period={period} />
        <MonthlyTotalsWidget period={period} />
      </div>

      <Card className="gap-0 pb-0">
        {/* CardAction: 카드 제목 줄의 오른쪽 끝 자리 (shadcn Card 구성 요소) */}
        <CardHeader className="border-b pb-4">
          <CardTitle className="text-base font-semibold">최근 거래</CardTitle>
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
