import type { ReactNode } from 'react'
import { ArrowDownLeft, ArrowUpRight, Scale, type LucideIcon } from 'lucide-react'
import MoneyText from '@/components/common/MoneyText'
import { Card } from '@/components/ui/card'
import { cn } from '@/lib/utils'

interface LedgerSummaryProps {
  income: number
  expense: number
  balance: number
}

// 기간 요약: 수입 / 지출 / 합계 세 칸. 가계부 월 화면과 월별(연간) 화면에서 같이 쓴다.
// 합계 계산은 하지 않는다. service(나중엔 Backend)가 준 값을 그대로 보여준다 (결정 D4)
// 아이콘 배지는 대시보드 StatCard·거래 줄(TransactionRow)과 같은 모양이라 화면끼리 같은 언어로 읽힌다
function LedgerSummary({ income, expense, balance }: LedgerSummaryProps) {
  return (
    // grid-cols-3 + divide-x: 세 칸을 나란히 두고 칸 사이에만 세로선
    <Card className="grid grid-cols-3 gap-0 divide-x py-0">
      <SummaryCell label="수입" icon={ArrowDownLeft} badgeClassName="bg-income/10 text-income">
        <MoneyText amount={income} tone="income" />
      </SummaryCell>
      <SummaryCell label="지출" icon={ArrowUpRight} badgeClassName="bg-expense/10 text-expense">
        <MoneyText amount={expense} tone="expense" />
      </SummaryCell>
      <SummaryCell label="합계" icon={Scale} badgeClassName="bg-primary/10 text-primary">
        <MoneyText amount={balance} signed />
      </SummaryCell>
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
