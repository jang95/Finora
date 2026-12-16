import { ChartLine } from 'lucide-react'
import { Area, AreaChart, CartesianGrid, ReferenceLine, XAxis, YAxis } from 'recharts'
import MoneyText from '@/components/common/MoneyText'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { ChartContainer, ChartTooltip, ChartTooltipContent, type ChartConfig } from '@/components/ui/chart'
import { TONE_CLASSES } from '@/lib/tones'
import { cn } from '@/lib/utils'
import type { SavingBalancePoint } from '@/types/saving'
import { formatFullDate, formatMoneyCompact } from '@/utils/format'
import { getToday } from '@/utils/yearMonth'

// 쌓인 돈이라 총자산 추이 위젯과 같은 색(chart-1)을 쓴다
const chartConfig = {
  balance: { label: '쌓인 금액', color: 'var(--chart-1)' },
} satisfies ChartConfig

interface BalanceHistoryCardProps {
  history: SavingBalancePoint[] // Backend가 계산한 날짜별 누적 금액 (오래된 날짜부터)
  extendToToday: boolean // 진행 중이면 마지막 기록 뒤로 오늘까지 선을 잇는다
  targetAmount?: number // 자유저금 목표 금액. 있으면 목표선을 긋는다
}

// 'YYYY-MM-DD' → 그날 0시의 숫자(밀리초). 가로축에 날짜를 숫자로 놓기 위한 값
function toTime(date: string): number {
  const [year, month, day] = date.split('-').map(Number)
  return new Date(year, month - 1, day).getTime()
}

// 가로축 눈금: 숫자를 다시 '26.6.1' 모양으로
function formatTick(time: number): string {
  const date = new Date(time)
  return `${date.getFullYear() % 100}.${date.getMonth() + 1}.${date.getDate()}`
}

// 저금 상세의 누적 그래프: 기록할 때마다 금액이 어떻게 쌓였는지 보여준다.
function BalanceHistoryCard({ history, extendToToday, targetAmount }: BalanceHistoryCardProps) {
  const today = getToday()
  const last = history[history.length - 1]
  // 마지막 기록 뒤로 금액은 그대로이므로 같은 금액의 점을 오늘에 하나 더 둔다 (새로 계산하는 값이 아니다).
  // 'YYYY-MM-DD'는 글자 순서가 날짜 순서와 같아서 <로 바로 비교할 수 있다
  const points = extendToToday && last.date < today ? [...history, { date: today, balance: last.balance }] : history
  const chartData = points.map((p) => ({ ...p, time: toTime(p.date) }))

  return (
    <Card>
      <CardHeader className="flex flex-row items-center gap-3">
        <span aria-hidden="true" className={cn('flex size-10 shrink-0 items-center justify-center rounded-xl', TONE_CLASSES.blue)}>
          <ChartLine className="size-5" />
        </span>
        <div className="flex min-w-0 flex-col gap-0.5">
          <CardTitle>쌓인 금액</CardTitle>
          <CardDescription>
            {targetAmount === undefined ? '기록할 때마다 바뀐 금액' : '점선은 목표 금액'}
          </CardDescription>
        </div>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        <ChartContainer config={chartConfig} className="aspect-auto h-56 w-full">
          <AreaChart data={chartData} margin={{ top: 8, left: 0, right: 12 }} accessibilityLayer>
            <CartesianGrid vertical={false} strokeDasharray="3 4" />
            {/* type="number" + scale="time": 기록 사이의 실제 날짜 간격만큼 점을 띄운다.
                기본(category)은 점을 똑같은 간격으로 놓아서, 하루 뒤 입금과 반년 뒤 입금이 같은 거리로 보인다 */}
            <XAxis
              dataKey="time"
              type="number"
              scale="time"
              domain={['dataMin', 'dataMax']}
              tickFormatter={formatTick}
              tickLine={false}
              axisLine={false}
              tickMargin={10}
              minTickGap={32}
            />
            <YAxis tickFormatter={formatMoneyCompact} tickLine={false} axisLine={false} width={52} />
            <ChartTooltip
              content={
                <ChartTooltipContent
                  // 제목은 숫자(time)가 아니라 그 점의 날짜로. payload[0].payload = 차트에 넘긴 원래 데이터 한 줄
                  labelFormatter={(_, payload) => formatFullDate(String(payload[0]?.payload.date))}
                  formatter={(value) => (
                    <div className="flex w-full items-center gap-2">
                      <span className="text-muted-foreground">{chartConfig.balance.label}</span>
                      <MoneyText amount={Number(value)} className="ml-auto font-medium" />
                    </div>
                  )}
                />
              }
            />
            {/* ifOverflow="extendDomain": 목표가 지금 금액보다 훨씬 커도 선이 보이게 세로축을 늘린다 */}
            {targetAmount !== undefined && (
              <ReferenceLine y={targetAmount} ifOverflow="extendDomain" stroke="var(--muted-foreground)" strokeDasharray="6 4" />
            )}
            {/* type="stepAfter": 계단 모양. 금액은 입금한 날 한 번에 오르고 다음 기록까지 그대로이므로,
                비스듬히 이으면 그 사이에 조금씩 늘어난 것처럼 잘못 보인다 */}
            <Area
              dataKey="balance"
              type="stepAfter"
              stroke="var(--color-balance)"
              strokeWidth={2.5}
              fill="var(--color-balance)"
              fillOpacity={0.15}
              dot={{ r: 3 }}
              activeDot={{ r: 5 }}
            />
          </AreaChart>
        </ChartContainer>

        {/* 그래프를 볼 수 없거나 정확한 값이 필요할 때를 위한 표 (통계 위젯과 같은 방식) */}
        <details className="text-sm">
          <summary className="cursor-pointer text-muted-foreground">표로 보기</summary>
          <table className="mt-2 w-full tabular-nums">
            <thead className="text-muted-foreground">
              <tr>
                <th className="py-1 text-left font-medium">날짜</th>
                <th className="py-1 text-right font-medium">쌓인 금액</th>
              </tr>
            </thead>
            <tbody>
              {history.map((p) => (
                <tr key={p.date} className="border-t">
                  <td className="py-1">{formatFullDate(p.date)}</td>
                  <td className="py-1 text-right">
                    <MoneyText amount={p.balance} />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </details>
      </CardContent>
    </Card>
  )
}

export default BalanceHistoryCard
