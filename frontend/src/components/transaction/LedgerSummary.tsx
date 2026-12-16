import type { ReactNode } from 'react'
import { ArrowDownLeft, ArrowUpRight, PiggyBank, Scale, type LucideIcon } from 'lucide-react'
import MoneyText from '@/components/common/MoneyText'
import { Card } from '@/components/ui/card'
import { cn } from '@/lib/utils'

interface LedgerSummaryProps {
  income: number
  expense: number
  balance: number
  // 저금 줄. 가계부 화면만 넘긴다 (통계의 기간 요약 위젯은 생략 → 줄이 나오지 않는다)
  saving?: { label: string; netSaved: number; balanceAfterSaving: number }
}

// 기간 요약: 수입 / 지출 / 합계 세 칸. 가계부 월 화면과 월별(연간) 화면에서 같이 쓴다.
// 합계 계산은 하지 않는다. service(나중엔 Backend)가 준 값을 그대로 보여준다 (결정 D4)
// 아이콘 배지는 대시보드 StatCard·거래 줄(TransactionRow)과 같은 모양이라 화면끼리 같은 언어로 읽힌다
function LedgerSummary({ income, expense, balance, saving }: LedgerSummaryProps) {
  // 저금을 안 쓰는 사람이나 저금이 없는 달에는 남은 돈이 합계와 같으므로 줄을 숨긴다
  const showSaving = saving !== undefined && saving.netSaved !== 0

  return (
    <Card className="gap-0 py-0">
      {/* grid-cols-3 + divide-x: 세 칸을 나란히 두고 칸 사이에만 세로선 */}
      <div className="grid grid-cols-3 divide-x">
        <SummaryCell label="수입" icon={ArrowDownLeft} badgeClassName="bg-income/10 text-income">
          <MoneyText amount={income} tone="income" />
        </SummaryCell>
        <SummaryCell label="지출" icon={ArrowUpRight} badgeClassName="bg-expense/10 text-expense">
          <MoneyText amount={expense} tone="expense" />
        </SummaryCell>
        <SummaryCell label="합계" icon={Scale} badgeClassName="bg-primary/10 text-primary">
          <MoneyText amount={balance} signed />
        </SummaryCell>
      </div>
      {showSaving && (
        // 합계 아래 보조 줄: 저금은 지출이 아니라서(결정 D24) 위 세 칸에 넣지 않고 따로 보여준다
        <dl className="flex flex-wrap items-center justify-between gap-x-6 gap-y-1.5 border-t px-4 py-3 text-sm">
          <div className="flex w-full items-center justify-between gap-2 sm:w-auto">
            <dt className="flex items-center gap-1.5 text-muted-foreground">
              <PiggyBank aria-hidden="true" className="size-4 text-primary" />
              {saving.label}
            </dt>
            <dd className="font-semibold">
              <MoneyText amount={saving.netSaved} signed />
            </dd>
          </div>
          <div className="flex w-full items-center justify-between gap-2 sm:w-auto">
            <dt className="text-muted-foreground">저금 후 남은 돈</dt>
            <dd className="font-semibold">
              <MoneyText amount={saving.balanceAfterSaving} signed />
            </dd>
          </div>
        </dl>
      )}
    </Card>
  )
}

// [children] 여는 태그와 닫는 태그 사이에 넣은 내용이 children prop으로 들어온다.
//   <SummaryCell label="수입"><MoneyText .../></SummaryCell> → children = <MoneyText .../>
//   ReactNode: 화면에 그릴 수 있는 모든 것(요소, 문자열, 숫자, null 등)의 타입
// icon: LucideIcon — 아이콘 "컴포넌트 자체"를 prop으로 받는다. 받은 쪽에서 <Icon />으로 그린다 (대시보드 StatCard와 같은 방식)
function SummaryCell({
  label,
  icon: Icon,
  badgeClassName,
  children,
}: {
  label: string
  icon: LucideIcon
  badgeClassName: string
  children: ReactNode
}) {
  return (
    // 모바일(3칸이 좁음): 가운데 정렬, 배지는 글자 위. sm 이상: 왼쪽 정렬, 배지 옆에 글자
    <div className="flex min-w-0 flex-col items-center gap-1.5 px-2 py-3 text-center sm:flex-row sm:gap-3 sm:px-4 sm:py-4 sm:text-left">
      <span
        aria-hidden="true"
        className={cn('flex size-7 shrink-0 items-center justify-center rounded-full sm:size-9', badgeClassName)}
      >
        <Icon className="size-4" />
      </span>
      <div className="flex min-w-0 flex-col gap-0.5">
        <span className="text-xs text-muted-foreground">{label}</span>
        {/* [overflow-wrap:anywhere]: 띄어쓰기 없는 긴 금액도 칸을 넘치지 않게 (DashboardPage StatCard 설명 참고) */}
        <span className="text-xs font-semibold [overflow-wrap:anywhere] sm:text-base">{children}</span>
      </div>
    </div>
  )
}

export default LedgerSummary
