import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router'
import { LoaderCircle, RefreshCw, Sparkles } from 'lucide-react'
import WidgetCard from '@/components/statistics/WidgetCard'
import { Button } from '@/components/ui/button'
import { ApiError } from '@/services/api'
import {
  aiReportQueryKey,
  aiStatusQueryKey,
  generateAiReport,
  getAiReport,
  getAiStatus,
} from '@/services/aiService'
import type { AiReport } from '@/types/ai'
import { formatDateTime } from '@/utils/format'
import { parseDate, type Period } from '@/utils/period'
import { addMonths, getThisMonth, type YearMonth } from '@/utils/yearMonth'

interface AiMonthlyAnalysisCardProps {
  period: Period
}

// 분석할 달: 고른 기간이 "월"이면 그 달, 아니면(주·연·직접 지정 등) 가장 최근에 끝난 달(지난달).
// 미래 달은 서버가 거절하므로(400) 그때도 지난달로 바꾼다. isFallback: 고른 기간과 다른 달을 보여주는지 (안내 문구용)
function getTargetMonth(period: Period): { target: YearMonth; isFallback: boolean } {
  const thisMonth = getThisMonth()
  const lastMonth = addMonths(thisMonth, -1)
  if (period.unit !== 'month') return { target: lastMonth, isFallback: true }
  const from = parseDate(period.from)
  const selected = { year: from.getFullYear(), month: from.getMonth() + 1 }
  // 연·월을 숫자 하나(2026*12+11)로 바꿔 크기를 비교한다
  const isFuture = selected.year * 12 + selected.month > thisMonth.year * 12 + thisMonth.month
  return isFuture ? { target: lastMonth, isFallback: true } : { target: selected, isFallback: false }
}

// 통계 화면 맨 아래 "AI 월간 분석" 카드 (결정 D38).
// 위젯 대시보드(드래그 배치)에 넣지 않은 이유: 위젯 id는 Backend 배치 저장 API가 아는 목록과 같아야 해서
// 위젯으로 만들면 Backend도 고쳐야 한다. 또 분석은 버튼을 눌러야 만들어지는 "일회성 결과"라 그래프 위젯과 성격이 다르다.
function AiMonthlyAnalysisCard({ period }: AiMonthlyAnalysisCardProps) {
  const { target, isFallback } = getTargetMonth(period)
  const queryClient = useQueryClient()

  const statusQuery = useQuery({ queryKey: aiStatusQueryKey, queryFn: getAiStatus })
  const status = statusQuery.data
  const consented = status?.consented ?? false

  // 저장된 분석. 동의한 사람만 불러온다 (동의를 끄면 서버에서 지워져서 어차피 없다).
  // 없으면 service가 null을 돌려준다 (404 → null, aiService 참고)
  const reportQuery = useQuery({
    queryKey: aiReportQueryKey(target.year, target.month),
    queryFn: () => getAiReport(target.year, target.month),
    enabled: consented,
  })

  // 분석 만들기 (useMutation 설명은 StatisticsPage 참고). mutate({ year, month })로 부른다.
  //   variables: 마지막으로 mutate에 넘긴 값. 기간을 바꾼 뒤에도 "어느 달을 만들고 있는지/실패했는지" 알 수 있다.
  //   onSuccess: 받은 분석을 그 달 캐시에 바로 넣고(setQueryData), 그 달 분석과 상태(오늘 쓴 횟수)를 다시 불러오게 한다.
  //   onError: 실패도 하루 횟수에 들어가고, "동의 필요"처럼 상태가 바뀌었을 수 있어서 상태를 다시 불러온다
  const generateMutation = useMutation({
    mutationFn: ({ year, month }: YearMonth) => generateAiReport(year, month),
    onSuccess: (report, { year, month }) => {
      queryClient.setQueryData(aiReportQueryKey(year, month), report)
      return Promise.all([
        queryClient.invalidateQueries({ queryKey: aiReportQueryKey(year, month) }),
        queryClient.invalidateQueries({ queryKey: aiStatusQueryKey }),
      ])
    },
    onError: () => queryClient.invalidateQueries({ queryKey: aiStatusQueryKey }),
  })

  // 지금 보고 있는 달의 생성·실패인지. 다른 달을 만드는 중이면 이 달 버튼은 잠그기만 한다 (서버도 한 사람당 동시에 하나만 허용)
  const vars = generateMutation.variables
  const isThisMonth = vars !== undefined && vars.year === target.year && vars.month === target.month
  const isGenerating = generateMutation.isPending && isThisMonth
  const generateError = !generateMutation.isPending && isThisMonth ? generateMutation.error : null

  const limitReached = status !== undefined && status.usedToday >= status.dailyLimit
  const canGenerate = status !== undefined && status.configured && consented && !limitReached && !generateMutation.isPending

  function generate() {
    generateMutation.mutate(target)
  }

  // 이번 달은 아직 끝나지 않아 오늘까지의 값으로 분석한다는 것을 알려준다 (서버 입력의 isMonthInProgress와 같은 뜻)
  const thisMonth = getThisMonth()
  const isInProgress = target.year === thisMonth.year && target.month === thisMonth.month
  const note = isFallback ? ' · 최근에 끝난 달 (기간을 "월"로 고르면 그 달)' : isInProgress ? ' · 진행 중인 달 (오늘까지의 값)' : ''
  const description = `${target.year}년 ${target.month}월${note}`

  return (
    <WidgetCard
      title="AI 월간 분석"
      description={description}
      icon={Sparkles}
      tone="primary"
      error={statusQuery.error ?? reportQuery.error}
      isLoading={status === undefined || (consented && reportQuery.isPending)}
    >
      {status !== undefined && (
        <>
          {!consented ? (
            // 동의 전: 저장된 분석도 없으므로 설정 안내만
            <p className="text-sm text-muted-foreground">
              {status.configured ? '' : '관리자가 아직 이 서버에 AI 분석을 설정하지 않았습니다. '}
              AI 분석을 쓰려면{' '}
              <Link to="/settings" className="font-medium text-primary underline-offset-4 hover:underline">
                설정
              </Link>
              에서 보내는 데이터를 확인하고 동의하세요.
            </p>
          ) : (
            <>
              {reportQuery.data ? (
                <ReportView report={reportQuery.data} />
              ) : !status.configured ? (
                <p className="text-sm text-muted-foreground">관리자가 아직 이 서버에 AI 분석을 설정하지 않아 분석을 만들 수 없습니다.</p>
              ) : (
                !isGenerating && (
                  <p className="text-sm text-muted-foreground">이 달의 AI 분석이 아직 없습니다. 버튼을 누르면 이 달의 집계값을 보내 분석을 만듭니다.</p>
                )
              )}

              {/* 만드는 중: 수십 초 걸리므로 무엇을 기다리는지 알려준다. role="status": 화면 낭독기가 바뀐 문구를 읽어준다 */}
              {isGenerating && (
                <p role="status" className="flex items-center gap-2 text-sm text-muted-foreground">
                  <LoaderCircle aria-hidden="true" className="size-4 shrink-0 animate-spin" />
                  AI가 분석하는 중입니다. 보통 수십 초 걸립니다.
                </p>
              )}

              {/* 실패: 서버가 준 문구(하루 한도, AI가 바쁨 등) + 다시 시도 */}
              {generateError && (
                <div role="alert" className="flex flex-col gap-2 rounded-lg border border-destructive/40 bg-destructive/5 p-3 text-sm sm:flex-row sm:items-center sm:justify-between">
                  <p className="text-destructive">{generateError.message}</p>
                  {/* 하루 한도는 다시 눌러도 같은 오류라 버튼을 빼고, 나머지는 바로 다시 시도할 수 있게 한다 */}
                  {canGenerate && !(generateError instanceof ApiError && generateError.code === 'daily_limit') && (
                    <Button type="button" variant="outline" size="sm" onClick={generate}>
                      <RefreshCw />
                      다시 시도
                    </Button>
                  )}
                </div>
              )}

              {status.configured && (
                <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
                  <Button type="button" onClick={generate} disabled={!canGenerate} aria-busy={isGenerating}>
                    {isGenerating ? <LoaderCircle className="animate-spin" /> : reportQuery.data ? <RefreshCw /> : <Sparkles />}
                    {isGenerating ? '분석 중...' : reportQuery.data ? '다시 분석' : 'AI 분석 만들기'}
                  </Button>
                  <span className="text-xs text-muted-foreground">
                    오늘 {status.usedToday}/{status.dailyLimit}회 사용{limitReached ? ' · 내일 다시 만들 수 있습니다' : ''}
                  </span>
                </div>
              )}
            </>
          )}

          <p className="border-t pt-3 text-xs text-muted-foreground">AI가 만든 참고 의견입니다. 금융 상품 권유가 아닙니다.</p>
        </>
      )}
    </WidgetCard>
  )
}

// 저장된 분석 내용: 요약 → 눈에 띄는 점 → 카테고리별 의견 → 제안 → 만든 시각·모델
function ReportView({ report }: { report: AiReport }) {
  const { summary, highlights, spending, suggestions } = report.report
  return (
    <div className="flex flex-col gap-5">
      <p className="leading-relaxed">{summary}</p>

      {/* PC(lg 이상)에서는 두 목록을 나란히, 좁으면 위아래로 */}
      <div className="grid gap-5 lg:grid-cols-2">
        {highlights.length > 0 && (
          <section className="flex flex-col gap-2">
            <h3 className="text-sm font-semibold">눈에 띄는 점</h3>
            <ul className="flex flex-col gap-2">
              {highlights.map((item, index) => (
                // AI 결과에는 고유 id가 없고 순서가 바뀌지 않아서 index를 key로 쓴다
                <li key={index} className="rounded-lg bg-muted/60 px-3 py-2 text-sm">
                  <p className="font-medium">{item.title}</p>
                  <p className="text-muted-foreground">{item.detail}</p>
                </li>
              ))}
            </ul>
          </section>
        )}
        {spending.length > 0 && (
          <section className="flex flex-col gap-2">
            <h3 className="text-sm font-semibold">카테고리별 의견</h3>
            <ul className="flex flex-col gap-2">
              {spending.map((item, index) => (
                <li key={index} className="rounded-lg bg-muted/60 px-3 py-2 text-sm">
                  <p className="font-medium">{item.category}</p>
                  <p className="text-muted-foreground">{item.comment}</p>
                </li>
              ))}
            </ul>
          </section>
        )}
      </div>

      {suggestions.length > 0 && (
        <section className="flex flex-col gap-2">
          <h3 className="text-sm font-semibold">제안</h3>
          <ol className="flex list-decimal flex-col gap-1 pl-5 text-sm">
            {suggestions.map((text, index) => (
              <li key={index}>{text}</li>
            ))}
          </ol>
        </section>
      )}

      <p className="text-xs text-muted-foreground">
        {formatDateTime(report.createdAt)} 분석 · {report.model}
      </p>
    </div>
  )
}

export default AiMonthlyAnalysisCard
