import { CalendarCheck, Check, CircleAlert, Clock, type LucideIcon } from 'lucide-react'
import MoneyText from '@/components/common/MoneyText'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { TONE_CLASSES } from '@/lib/tones'
import { cn } from '@/lib/utils'
import type { SavingWeek, SavingWeekStatus } from '@/types/saving'

// 상태별 모양. 색만으로 구분하지 않도록 글자와 아이콘도 함께 둔다 (색각 이상 대비)
// Record<SavingWeekStatus, …>: 상태가 하나라도 빠지면 TypeScript가 에러로 알려준다
const STATUS_STYLES: Record<SavingWeekStatus, { label: string; icon?: LucideIcon; tile: string; text: string }> = {
  Paid: { label: '납입', icon: Check, tile: 'border-primary/30 bg-primary/10', text: 'text-primary' },
  Missed: { label: '밀림', icon: CircleAlert, tile: 'border-dashed border-expense/60 bg-expense/5', text: 'text-expense' },
  Current: { label: '이번 주', icon: Clock, tile: 'border-primary ring-2 ring-primary/40', text: 'text-primary' },
  Upcoming: { label: '예정', tile: '', text: 'text-muted-foreground' },
}

// '2026-07-02' → "7.2". 타일이 좁아서 짧게 쓴다
function formatShortDate(date: string): string {
  const [, month, day] = date.split('-').map(Number)
  return `${month}.${day}`
}

// 저금 상세의 26주 계획표: 도장판처럼 한 주를 타일 하나로 보여준다. 날짜·금액·상태는 모두 Backend가 계산한다.
function WeeklyPlanCard({ weeks }: { weeks: SavingWeek[] }) {
  const paidCount = weeks.filter((w) => w.status === 'Paid').length
  const missedCount = weeks.filter((w) => w.status === 'Missed').length

  return (
    <Card>
      <CardHeader className="flex flex-row items-center gap-3">
        <span aria-hidden="true" className={cn('flex size-10 shrink-0 items-center justify-center rounded-xl', TONE_CLASSES.green)}>
          <CalendarCheck className="size-5" />
        </span>
        <div className="flex min-w-0 flex-col gap-0.5">
          {/* 만기일에 따라 주 수가 다를 수 있어서 26을 직접 쓰지 않는다 */}
          <CardTitle>{weeks.length}주 계획표</CardTitle>
          <CardDescription>
            {paidCount}주 납입
            {missedCount > 0 && <span className="font-medium text-expense"> · {missedCount}주 밀림</span>}
          </CardDescription>
        </div>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {/* <ol>: 순서가 있는 목록 (1주차, 2주차 …). 화면낭독기가 순서를 읽어 준다 */}
        <ol className="grid grid-cols-3 gap-2 sm:grid-cols-4 xl:grid-cols-6">
          {weeks.map((week) => {
            const style = STATUS_STYLES[week.status]
            const Icon = style.icon
            return (
              <li
                key={week.week}
                // aria-current="date": 화면낭독기에 "지금 해당하는 날짜"라고 알린다
                aria-current={week.status === 'Current' ? 'date' : undefined}
                className={cn('flex min-w-0 flex-col gap-1 rounded-lg border p-2.5', style.tile)}
              >
                <div className="flex items-baseline justify-between gap-1 text-xs">
                  <span className="font-semibold">{week.week}주</span>
                  <span className="text-muted-foreground tabular-nums">{formatShortDate(week.date)}</span>
                </div>
                <MoneyText amount={week.amount} className="text-sm font-semibold [overflow-wrap:anywhere]" />
                <span className={cn('flex items-center gap-1 text-xs font-medium', style.text)}>
                  {Icon && <Icon aria-hidden="true" className="size-3.5" />}
                  {style.label}
                </span>
              </li>
            )
          })}
        </ol>
        <p className="text-xs text-muted-foreground">지금까지 넣은 원금을 1주차부터 차례로 채워서 표시합니다.</p>
      </CardContent>
    </Card>
  )
}

export default WeeklyPlanCard
