import { ChevronRight } from 'lucide-react'
import MoneyText from '@/components/common/MoneyText'
import { Card } from '@/components/ui/card'
import { cn } from '@/lib/utils'
import type { MonthlyBalance } from '@/types/transaction'

interface MonthlyBalanceTableProps {
  months: MonthlyBalance[]
  // 달을 누르면 부모가 그 달의 목록 탭으로 이동한다
  onSelectMonth: (month: number) => void
  // 보고 있는 해가 올해면 이번 달(1~12), 아니면 null. 이번 달 줄을 강조한다
  currentMonth: number | null
}

// 한 해의 월별 수입/지출/합계 표. 행을 누르면 그 달로 내려간다(드릴다운).
function MonthlyBalanceTable({ months, onSelectMonth, currentMonth }: MonthlyBalanceTableProps) {
  return (
    <Card className="gap-0 py-0">
      {/* 표 대신 목록 + grid로 만든다. 행 전체를 button으로 만들어야 키보드로도 누를 수 있는데,
          <tr>은 button이 될 수 없기 때문. grid-cols-[...]: 열 너비를 직접 정한다 (월 칸은 좁게, 금액 3칸은 같은 비율) */}
      <div className="grid grid-cols-[3rem_1fr_1fr_1fr_1rem] gap-2 border-b bg-muted px-4 py-2.5 text-xs font-semibold text-muted-foreground">
        <span>월</span>
        <span className="text-right">수입</span>
        <span className="text-right">지출</span>
        <span className="text-right">합계</span>
      </div>
      <ul className="divide-y">
        {months.map((m) => {
          const isEmpty = m.income === 0 && m.expense === 0
          const isCurrent = m.month === currentMonth
          return (
            <li key={m.month}>
              <button
                type="button"
                onClick={() => onSelectMonth(m.month)}
                // aria-current="date": 화면낭독기에 "이번 달"임을 알린다 (눈에 보이는 강조와 같은 정보)
                aria-current={isCurrent ? 'date' : undefined}
                className={cn(
                  // min-h-11: 누르기 쉬운 높이(44px)
                  'grid min-h-11 w-full grid-cols-[3rem_1fr_1fr_1fr_1rem] items-center gap-2 px-4 py-3 text-left text-xs transition-colors hover:bg-primary/5 sm:text-sm',
                  // 이번 달: 왼쪽 포인트 색 막대 + 옅은 배경 (사이드바 선택 메뉴와 같은 표시 방식)
                  isCurrent && 'bg-primary/10 shadow-[inset_3px_0_0_var(--primary)] hover:bg-primary/10',
                  // 거래가 없는 달은 글자를 흐리게 해서 거래가 있는 달이 먼저 보이게 한다
                  isEmpty && !isCurrent && 'text-muted-foreground',
                )}
              >
                <span className={cn('font-medium', isCurrent && 'font-bold text-primary')}>{m.month}월</span>
                {isEmpty ? (
                  // 거래가 없는 달은 0원을 세 번 늘어놓지 않고 '-' 하나로 대신한다
                  <span className="col-span-3 text-right text-muted-foreground">-</span>
                ) : (
                  <>
                    {/* [overflow-wrap:anywhere]: 긴 금액이 칸을 넘치지 않게 (DashboardPage StatCard 설명 참고) */}
                    <MoneyText amount={m.income} tone="income" className="text-right [overflow-wrap:anywhere]" />
                    <MoneyText amount={m.expense} tone="expense" className="text-right [overflow-wrap:anywhere]" />
                    <MoneyText amount={m.balance} signed className="text-right font-semibold [overflow-wrap:anywhere]" />
                  </>
                )}
                <ChevronRight className="size-4 text-muted-foreground" aria-hidden />
              </button>
            </li>
          )
        })}
      </ul>
    </Card>
  )
}

export default MonthlyBalanceTable
