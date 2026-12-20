import { Landmark } from 'lucide-react'
import { Link } from 'react-router'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Bar, CartesianGrid, ComposedChart, Line, ReferenceLine, XAxis, YAxis } from 'recharts'
import MoneyText from '@/components/common/MoneyText'
import MoneyTooltip from '@/components/statistics/MoneyTooltip'
import WidgetCard from '@/components/statistics/WidgetCard'
import type { WidgetProps } from '@/components/statistics/widgets'
import { ChartContainer, ChartLegend, ChartLegendContent, type ChartConfig } from '@/components/ui/chart'
import {
  accountsQueryKey,
  assetHistoryQueryKey,
  assetSummaryQueryKey,
  getAccounts,
  getAssetHistory,
  getAssetSummary,
} from '@/services/assetService'
import type { AssetHistoryMonth } from '@/types/asset'
import { formatDate, formatMoneyCompact } from '@/utils/format'
import { formatPeriod, getMonthlyChartRange } from '@/utils/period'

// 계좌·저금·주식 색은 ⑫ 자산 배분 위젯과 같게(chart-1·2·3) 맞춰서 두 위젯을 같이 볼 때 헷갈리지 않게 한다.
// 총자산 선은 막대 색과 겹치지 않게 기본 글자색
const chartConfig = {
  accountTotal: { label: '계좌', color: 'var(--chart-1)' },
  savingTotal: { label: '저금', color: 'var(--chart-2)' },
  stockTotal: { label: '주식(매입금액)', color: 'var(--chart-3)' },
  totalAssets: { label: '총자산', color: 'var(--foreground)' },
} satisfies ChartConfig

// 위젯 ⑭ 자산 변화 (계좌 기준, 결정 D36): 달마다 말일 기준 계좌 잔액 + 저금 + 주식 매입금액.
// ⑪ 총자산 추이(가계부 기준: 누적 수입 − 지출)와 다른 숫자다 — 대시보드 대표 카드의 두 숫자와 같은 관계.
// 범위는 ⑪과 같다 (getMonthlyChartRange: 연 단위면 그해 1~12월, 아니면 기간 끝 달까지 6개월). 오늘 이후 달은 Backend가 뺀다.
function AssetHistoryWidget({ period }: WidgetProps) {
  const range = getMonthlyChartRange(period)
  // queryKey가 ['accounts', 'history', from, to] → 계좌·거래·저금·주식을 바꾼 화면이 ['accounts']를 invalidate하면 같이 새로 불러온다
  const historyQuery = useQuery({
    queryKey: assetHistoryQueryKey(range.from, range.to),
    queryFn: () => getAssetHistory(range.from, range.to),
    placeholderData: keepPreviousData,
  })
  // "계좌를 등록하세요" 안내는 정말 아무것도 없는 사용자에게만 보여준다. 대시보드 대표 카드와 같은 기준
  // (계좌가 1개 이상이거나 저금·주식이 있음). 두 queryKey 모두 자산 화면·대시보드와 같아서 캐시를 같이 쓴다
  const accountsQuery = useQuery({ queryKey: accountsQueryKey, queryFn: getAccounts })
  const assetSummaryQuery = useQuery({ queryKey: assetSummaryQueryKey, queryFn: getAssetSummary })
  const accounts = accountsQuery.data
  const assetSummary = assetSummaryQuery.data
  const hasNoAssets =
    accounts !== undefined &&
    assetSummary !== undefined &&
    accounts.length === 0 &&
    assetSummary.savingTotal === 0 &&
    assetSummary.stockTotal === 0

  const history = historyQuery.data
  // 자료가 없는 기간: 앞으로 올 기간(오늘 이후 달은 Backend가 빼서 빈 배열)이거나, 계좌를 만들기 전이라 모든 달이 0원
  const isEmptyPeriod =
    history !== undefined &&
    (history.length === 0 || history.every((m) => m.accountTotal === 0 && m.savingTotal === 0 && m.stockTotal === 0))

  return (
    <WidgetCard
      icon={Landmark}
      tone="blue"
      title="자산 변화 (계좌 기준)"
      description={`${period.unit === 'year' ? formatPeriod(period) : `${history?.length ?? 6}개월`}, 월말 기준 · 주식은 매입금액`}
      isStale={historyQuery.isPlaceholderData}
      error={historyQuery.error}
      isLoading={history === undefined}
    >
      {history &&
        (hasNoAssets ? (
          <p className="break-keep text-muted-foreground">
            계좌를 등록하면 자산 변화를 볼 수 있습니다.{' '}
            <Link to="/assets" className="text-primary underline-offset-4 hover:underline">
              자산 화면으로 가기
            </Link>
          </p>
        ) : isEmptyPeriod ? (
          <p className="break-keep text-muted-foreground">이 기간에는 아직 자료가 없습니다.</p>
        ) : (
          <AssetHistoryChart history={history} />
        ))}
    </WidgetCard>
  )
}

function AssetHistoryChart({ history }: { history: AssetHistoryMonth[] }) {
  const chartData = history.map((m) => {
    const [year, month] = m.month.split('-').map(Number)
    return { ...m, year, monthNumber: month, label: month === 1 ? `${year % 100}년 1월` : `${month}월` }
  })
  // 이번 달처럼 말일이 아닌 날이 기준인 달이 있으면 표 아래에 알려 준다 (마지막 달만 해당)
  const last = history[history.length - 1]
  const lastIsPartial = last !== undefined && !isMonthEnd(last.date)

  return (
    <>
      <ChartContainer config={chartConfig} className="aspect-auto h-64 w-full">
        {/* [ComposedChart] 막대(Bar)와 선(Line)을 한 차트에 같이 그린다.
            stackOffset="sign": 쌓을 때 양수는 0 위로, 음수(마이너스 통장 등)는 0 아래로 따로 쌓는다 */}
        <ComposedChart data={chartData} stackOffset="sign" margin={{ top: 8, right: 8, left: 0, bottom: 0 }} accessibilityLayer>
          <CartesianGrid vertical={false} strokeDasharray="3 4" />
          <XAxis dataKey="label" tickLine={false} axisLine={false} />
          <YAxis tickFormatter={formatMoneyCompact} tickLine={false} axisLine={false} width={52} />
          <ReferenceLine y={0} stroke="var(--muted-foreground)" strokeDasharray="3 3" />
          <MoneyTooltip config={chartConfig} />
          <ChartLegend content={<ChartLegendContent />} itemSorter={null} />
          {/* stackId가 같은 막대는 한 막대에 쌓인다 (CategoryMonthlyWidget 설명 참고) */}
          <Bar dataKey="accountTotal" stackId="assets" fill="var(--color-accountTotal)" stroke="var(--card)" strokeWidth={1} barSize={24} />
          <Bar dataKey="savingTotal" stackId="assets" fill="var(--color-savingTotal)" stroke="var(--card)" strokeWidth={1} barSize={24} />
          <Bar dataKey="stockTotal" stackId="assets" fill="var(--color-stockTotal)" stroke="var(--card)" strokeWidth={1} barSize={24} />
          {/* 총자산 선: 막대 색과 헷갈리지 않게 점 + 실선. 값은 Backend가 더한 totalAssets를 그대로 쓴다 */}
          <Line dataKey="totalAssets" type="monotone" stroke="var(--color-totalAssets)" strokeWidth={2} dot={{ r: 3 }} activeDot={{ r: 5 }} />
        </ComposedChart>
      </ChartContainer>

      {/* 색만으로 구분하지 않도록 표를 같이 둔다. 칸이 5개라 좁은 화면(sm 미만)에서는 금액을 짧게(380만) 써서 한 화면에 들어가게 한다 */}
      <details className="text-sm">
        <summary className="cursor-pointer text-muted-foreground">표로 보기</summary>
        <div className="mt-2 overflow-x-auto">
          <table className="w-full tabular-nums">
            <thead className="text-muted-foreground">
              <tr>
                <th className="py-1 text-left font-medium">월</th>
                <th className="py-1 text-right font-medium">계좌</th>
                <th className="py-1 text-right font-medium">저금</th>
                <th className="py-1 text-right font-medium">주식</th>
                <th className="py-1 text-right font-medium">총자산</th>
              </tr>
            </thead>
            <tbody>
              {chartData.map((m) => (
                <tr key={m.month} className="border-t">
                  {/* 월 칸도 좁은 화면에서는 차트 가로축과 같은 짧은 이름(12월, 26년 1월) */}
                  <td className="py-1 whitespace-nowrap">
                    <span className="sm:hidden">{m.label}</span>
                    <span className="hidden sm:inline">
                      {m.year}년 {m.monthNumber}월
                    </span>
                  </td>
                  <td className="py-1 pl-2 text-right">
                    <TableMoney amount={m.accountTotal} />
                  </td>
                  <td className="py-1 pl-2 text-right">
                    <TableMoney amount={m.savingTotal} />
                  </td>
                  <td className="py-1 pl-2 text-right">
                    <TableMoney amount={m.stockTotal} />
                  </td>
                  <td className="py-1 pl-2 text-right font-semibold">
                    <TableMoney amount={m.totalAssets} />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>
      <p className="text-xs text-muted-foreground">
        주식은 그때 보유한 수량의 매입금액이라 자산 화면(평가금액)과 다를 수 있습니다.
        {lastIsPartial && ` 마지막 달은 ${formatDate(last.date)} 기준입니다.`}
      </p>
    </>
  )
}

// 표 칸의 금액: 좁은 화면은 짧게(formatMoneyCompact), sm(640px)부터는 원 단위까지 (MoneyText).
// 둘 다 그려 두고 Tailwind의 sm:hidden / hidden sm:inline으로 화면 폭에 맞는 하나만 보이게 한다 (JavaScript로 폭을 재지 않아도 된다)
function TableMoney({ amount }: { amount: number }) {
  return (
    <>
      <span className="whitespace-nowrap sm:hidden">{formatMoneyCompact(amount)}</span>
      <MoneyText amount={amount} className="hidden whitespace-nowrap sm:inline" />
    </>
  )
}

// 'YYYY-MM-DD'가 그달 말일인지. new Date(연, 월, 0) = "다음 달 0일" = 이번 달 말일 (월은 0부터 세므로 month가 곧 다음 달)
function isMonthEnd(date: string): boolean {
  const [year, month, day] = date.split('-').map(Number)
  return new Date(year, month, 0).getDate() === day
}

export default AssetHistoryWidget
