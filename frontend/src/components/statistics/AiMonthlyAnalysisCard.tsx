import { useEffect, useRef, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router'
import { LoaderCircle, RefreshCw, Sparkles } from 'lucide-react'
import WidgetCard from '@/components/statistics/WidgetCard'
import { Button } from '@/components/ui/button'
import { ApiError } from '@/services/api'
import { aiReportQueryKey, aiStatusQueryKey, generateAiReport, getAiReport, getAiStatus } from '@/services/aiService'
import type { AiProvider, AiReportContent } from '@/types/ai'
import { formatDateTime, parseServerDateTime } from '@/utils/format'
import { parseDate, type Period } from '@/utils/period'
import { addMonths, getThisMonth, type YearMonth } from '@/utils/yearMonth'

interface AiMonthlyAnalysisCardProps {
  period: Period
}

// 만드는 중일 때 서버에 "다 됐나요?"를 물어보는 간격 (5초)
const POLL_INTERVAL_MS = 5000

// 분석할 달: 고른 기간이 "월"이면 그 달, 아니면(주·연·직접 지정 등) 가장 최근에 끝난 달(지난달).
// 미래 달은 서버가 거절하므로(400) 그때도 지난달로 바꾼다. isFallback: 고른 기간과 다른 달을 보여주는지 (안내 문구용)
// "이번 달"은 이 기기의 시간대로 정한다(getThisMonth). 서버는 한국 시간(KST, 결정 D18) 기준이라
// 외국 시간대 기기에서는 월이 바뀌는 순간 몇 시간 어긋날 수 있다. 한국에 사는 가족용이라 따로 맞추지 않는다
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

// 서버 시각(since)부터 지금까지 몇 분 지났는지. since가 없으면 null.
// 화면이 "2분째"로 저절로 바뀌도록 15초마다 지금 시각(now)을 새로 넣어 다시 그리게 한다.
//   useState(() => Date.now()): 함수를 넘기면 처음 그릴 때 한 번만 부른다 (lazy initializer)
//   setInterval: 정해진 간격마다 함수를 부른다. useEffect가 돌려준 정리 함수(clearInterval)가 화면을 떠날 때·since가 바뀔 때 멈춘다
function useElapsedMinutes(since: string | null): number | null {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    if (since === null) return
    const id = setInterval(() => setNow(Date.now()), 15_000)
    return () => clearInterval(id)
  }, [since])
  if (since === null) return null
  // 기기 시계가 서버보다 조금 느리면 음수가 나올 수 있어 0 아래로는 내려가지 않게 한다
  return Math.max(0, Math.floor((now - parseServerDateTime(since).getTime()) / 60_000))
}

// 통계 화면 맨 아래 "AI 월간 분석" 카드 (결정 D38, D39).
// 위젯 대시보드(드래그 배치)에 넣지 않은 이유: 위젯 id는 Backend 배치 저장 API가 아는 목록과 같아야 해서
// 위젯으로 만들면 Backend도 고쳐야 한다. 또 분석은 버튼을 눌러야 만들어지는 "일회성 결과"라 그래프 위젯과 성격이 다르다.
//
// 분석은 서버가 뒤에서 몇 분 동안 만든다(D39). 그래서 "지금 만드는 중인지"는 이 화면이 기억하지 않고
// 서버가 준 status('generating' 등)를 그대로 믿는다 → 새로고침하거나 다른 화면에 다녀와도 같은 상태가 보인다.
function AiMonthlyAnalysisCard({ period }: AiMonthlyAnalysisCardProps) {
  const { target, isFallback } = getTargetMonth(period)
  const queryClient = useQueryClient()

  // 상태. 다른 달이 만드는 중이면(status.generating) 그 분석이 끝나 안내가 사라지도록 5초마다 다시 확인한다.
  // 보고 있는 달이 만드는 중이면 아래 reportQuery가 확인하고, 끝날 때 상태도 다시 불러오므로 여기서는 하지 않는다
  // (refetchInterval 함수 설명은 아래 reportQuery 참고)
  const isTarget = (v: YearMonth | null | undefined) => v != null && v.year === target.year && v.month === target.month
  const statusQuery = useQuery({
    queryKey: aiStatusQueryKey,
    queryFn: getAiStatus,
    refetchInterval: (query) => {
      const generating = query.state.data?.generating
      return generating && !isTarget(generating) ? POLL_INTERVAL_MS : false
    },
  })
  const status = statusQuery.data
  const consented = status?.consented ?? false
  // 다른 달의 분석이 진행 중인지 (서버가 한 사람당 하나만 허용해서 그동안은 이 달을 분석할 수 없다)
  const otherGenerating = status?.generating && !isTarget(status.generating) ? status.generating : null

  // 저장된 분석(+ 마지막 요청 상태). 동의한 사람만 불러온다 (동의를 끄면 서버에서 지워져서 어차피 없다).
  // 아직 요청한 적이 없으면 service가 null을 돌려준다 (404 → null, aiService 참고)
  //   [refetchInterval] 몇 ms마다 저절로 다시 불러올지(polling). false면 하지 않는다.
  //     숫자 대신 함수를 주면 불러올 때마다 "다음에도 할지"를 그때의 데이터(query.state.data)를 보고 정한다.
  //     → 만드는 중('generating')일 때만 5초마다 묻고, 끝나면(completed/failed) 저절로 멈춘다.
  //     브라우저 탭이 안 보일 때는 묻지 않고(refetchIntervalInBackground 기본 false), 돌아오면 바로 한 번 다시 불러온다
  const reportQuery = useQuery({
    queryKey: aiReportQueryKey(target.year, target.month),
    queryFn: () => getAiReport(target.year, target.month),
    enabled: consented,
    refetchInterval: (query) => (query.state.data?.status === 'generating' ? POLL_INTERVAL_MS : false),
  })
  const reportState = reportQuery.data
  const isGenerating = reportState?.status === 'generating'

  // 만드는 중 → 끝남(성공·실패)으로 바뀐 순간에 "오늘 쓴 횟수"를 한 번 다시 불러온다.
  //   useRef: 다시 그려도 값이 유지되지만, 바꿔도 화면을 다시 그리지 않는 상자 (직전 상태 기억용). useRef 설명은 StockFormDialog 참고
  //   (보고 있는 달을 바꿀 때도 한 번 불릴 수 있지만, 상태를 한 번 더 불러올 뿐이라 괜찮다)
  const lastReportStatusRef = useRef(reportState?.status)
  useEffect(() => {
    if (lastReportStatusRef.current === 'generating' && reportState?.status !== 'generating') {
      queryClient.invalidateQueries({ queryKey: aiStatusQueryKey })
    }
    lastReportStatusRef.current = reportState?.status
  }, [reportState?.status, queryClient])

  // 분석 요청 (useMutation 설명은 StatisticsPage 참고). mutate({ year, month })로 부른다.
  // 서버가 일을 "시작만" 하고 바로 202로 답하므로(aiService 참고) 요청 자체는 금방 끝난다.
  //   onSuccess: 받은 응답(status 'generating')을 그 달 캐시에 바로 넣는다.
  //     [setQueryData] 서버에 다시 묻지 않고 캐시 값을 직접 바꾼다 → 화면이 곧바로 "분석 중"으로 바뀌고,
  //     값의 status가 'generating'이라 위 refetchInterval이 5초마다 확인을 시작한다.
  //     요청도 하루 횟수에 들어가므로 상태(오늘 쓴 횟수)를 다시 불러온다.
  //   onError: 409 in_progress(이미 만드는 중)면 그 달 분석을 다시 불러와서 "분석 중" 화면을 보여준다.
  //     "동의 필요"·하루 한도처럼 상태가 바뀌었을 수 있으니 상태도 다시 불러온다
  //   (useMutation에 준 콜백은 화면을 떠난 뒤에 끝나도 실행된다)
  const generateMutation = useMutation({
    mutationFn: ({ year, month }: YearMonth) => generateAiReport(year, month),
    onSuccess: (accepted, { year, month }) => {
      queryClient.setQueryData(aiReportQueryKey(year, month), accepted)
      return queryClient.invalidateQueries({ queryKey: aiStatusQueryKey })
    },
    onError: (error, { year, month }) => {
      const tasks = [queryClient.invalidateQueries({ queryKey: aiStatusQueryKey })]
      if (error instanceof ApiError && error.code === 'in_progress') {
        tasks.push(queryClient.invalidateQueries({ queryKey: aiReportQueryKey(year, month) }))
      }
      return Promise.all(tasks)
    },
  })

  // 요청이 거절된 이유(하루 한도, 동의 필요 등). 지금 보고 있는 달에 대한 요청일 때만 보여준다.
  // 409 in_progress인데 이 달이 실제로 만드는 중이면 아래 "분석 중" 안내로 충분해서 숨긴다
  const requested = generateMutation.variables
  const isSameMonth = isTarget
  // 다른 달 때문에 409로 거절됐으면 버튼 아래 "○월 분석이 진행 중" 안내와 같은 말이라 숨긴다
  const isInProgressError = generateMutation.error instanceof ApiError && generateMutation.error.code === 'in_progress'
  const requestError =
    isSameMonth(requested) && generateMutation.error && !isGenerating && !(isInProgressError && otherGenerating)
      ? generateMutation.error
      : null
  const isRequesting = generateMutation.isPending && isSameMonth(requested)

  // 서버가 기록한 마지막 분석 실패 (만드는 중 시간 초과, AI 서버 꺼짐 등). 방금 요청이 거절됐다면 그 이유가 더 새 소식이라 그것만 보여준다
  const failedMessage =
    reportState?.status === 'failed' && !requestError ? (reportState.errorMessage ?? 'AI 분석을 만들지 못했습니다.') : null

  const limitReached = status !== undefined && status.usedToday >= status.dailyLimit
  const canGenerate =
    status !== undefined &&
    status.configured &&
    consented &&
    !limitReached &&
    !isGenerating &&
    otherGenerating === null &&
    !generateMutation.isPending

  function generate() {
    generateMutation.mutate(target)
  }

  // 이번 달은 아직 끝나지 않아 오늘까지의 값으로 분석한다는 것을 알려준다 (서버 입력의 isMonthInProgress와 같은 뜻)
  const thisMonth = getThisMonth()
  const isInProgress = isSameMonth(thisMonth)
  const note = isFallback ? ' · 최근에 끝난 달 (기간을 "월"로 고르면 그 달)' : isInProgress ? ' · 진행 중인 달 (오늘까지의 값)' : ''
  const description = `${target.year}년 ${target.month}월${note}`

  // 성공한 분석 내용. 다시 분석하는 중이거나 실패했으면 "이전 분석"으로 표시한다
  const content = reportState?.report ?? null
  const isPrevious = content !== null && reportState?.status !== 'completed'

  return (
    <WidgetCard
      title="AI 월간 분석"
      description={description}
      icon={Sparkles}
      tone="primary"
      // 5초마다 확인하다 한 번 실패해도(잠깐 끊김) 이미 받은 내용은 그대로 두고 다음 확인을 기다린다.
      // 처음 불러오기부터 실패했을 때만 오류 화면을 보여준다
      error={statusQuery.error ?? (reportState === undefined ? reportQuery.error : null)}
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
              에서 AI에 넘기는 데이터를 확인하고 동의하세요.
            </p>
          ) : (
            <>
              {/* 다 만든 분석은 맨 위에 */}
              {reportState && content && !isPrevious && (
                <ReportView content={content} createdAt={reportState.createdAt} model={reportState.model} />
              )}

              {/* "분석 중" 안내 = 화면 낭독기 알림 영역. role="status"는 "안의 내용이 바뀌면" 읽어 주는 영역이라
                  영역은 항상 두고 내용만 바꾼다 (분석을 시작하는 순간 영역을 새로 붙이면 읽지 않는 화면 낭독기가 있다).
                  비어 있을 때는 sr-only(눈에 안 보이고 자리도 차지하지 않음)로 둬서 카드에 빈 간격이 생기지 않게 한다 */}
              <div role="status" className={isGenerating ? undefined : 'sr-only'}>
                {isGenerating && reportState && <GeneratingNotice requestedAt={reportState.requestedAt} provider={status.provider} />}
              </div>

              {/* 실패: 서버가 준 문구(하루 한도, AI 서버 꺼짐, 시간 초과 등). 다시 시도는 아래 버튼이 맡는다 */}
              {(requestError || failedMessage) && (
                <p role="alert" className="rounded-lg border border-destructive/40 bg-destructive/5 p-3 text-sm wrap-break-word text-destructive">
                  {requestError ? requestError.message : failedMessage}
                </p>
              )}

              {content === null && !isGenerating && (
                <p className="text-sm text-muted-foreground">
                  {!status.configured
                    ? '관리자가 아직 이 서버에 AI 분석을 설정하지 않아 분석을 만들 수 없습니다.'
                    : reportState?.status === 'failed'
                      ? '아래 버튼으로 다시 분석할 수 있습니다.'
                      : '이 달의 AI 분석이 아직 없습니다. 버튼을 누르면 이 달의 집계값으로 분석을 만듭니다.'}
                </p>
              )}

              {status.configured && (
                <div className="flex flex-col gap-2">
                  <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
                    <Button type="button" onClick={generate} disabled={!canGenerate} aria-busy={isRequesting || isGenerating}>
                      {isRequesting || isGenerating ? (
                        <LoaderCircle className="motion-safe:animate-spin" />
                      ) : content || reportState ? (
                        <RefreshCw />
                      ) : (
                        <Sparkles />
                      )}
                      {isRequesting ? '요청 중...' : isGenerating ? '분석 중...' : content || reportState ? '다시 분석' : 'AI 분석 만들기'}
                    </Button>
                    <span className="text-xs text-muted-foreground">
                      오늘 {status.usedToday}/{status.dailyLimit}회 사용{limitReached ? ' · 내일 다시 만들 수 있습니다' : ''}
                    </span>
                  </div>
                  {otherGenerating && (
                    <p className="text-xs text-muted-foreground">
                      {otherGenerating.year}년 {otherGenerating.month}월 분석이 진행 중입니다. 끝난 뒤 다시 시도하세요.
                    </p>
                  )}
                  {isInProgress && (
                    <p className="text-xs text-muted-foreground">이번 달은 아직 진행 중이라, 월말에 다시 분석하면 더 정확합니다.</p>
                  )}
                </div>
              )}

              {/* 이전 분석: 새 분석 중이거나 실패했을 때 버튼 아래에 "이전 분석 결과"로 남겨 둔다 */}
              {reportState && content && isPrevious && (
                <div className="flex flex-col gap-3 border-t pt-4">
                  <p className="text-xs font-medium text-muted-foreground">이전 분석 결과</p>
                  <ReportView content={content} createdAt={reportState.createdAt} model={reportState.model} />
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

// "분석 중" 안내 상자. 서버가 뒤에서 만들고 있어서 화면을 떠나도 된다는 것과 지난 시간을 알려준다.
//   카드의 role="status" 영역 안에 들어간다. "N분째"는 1분마다 바뀌어서 매번 읽히지 않도록 aria-hidden으로 낭독에서 뺀다
//   motion-safe:animate-spin: OS의 "동작 줄이기"를 켠 사람에게는 돌지 않는다 (index.css의 reduced-motion도 참고)
function GeneratingNotice({ requestedAt, provider }: { requestedAt: string; provider: AiProvider }) {
  const elapsed = useElapsedMinutes(requestedAt)
  return (
    <div className="flex items-start gap-3 rounded-lg border border-primary/30 bg-primary/5 p-3 text-sm">
      <LoaderCircle aria-hidden="true" className="mt-0.5 size-4 shrink-0 text-primary motion-safe:animate-spin" />
      <div className="flex min-w-0 flex-col gap-1">
        <p className="font-medium">
          AI가 분석하고 있습니다
          <span aria-hidden="true" className="font-normal text-muted-foreground">
            {' · '}
            {elapsed === null || elapsed < 1 ? '방금 시작' : `${elapsed}분째`}
          </span>
        </p>
        <p className="text-muted-foreground">
          {provider === 'local'
            ? 'Finora 서버의 AI가 직접 계산해서 몇 분 걸릴 수 있습니다. '
            : '보통 1분 안에 끝납니다. '}
          다른 화면에 다녀오거나 창을 닫아도 분석은 계속되고, 끝나면 여기에 나타납니다.
        </p>
      </div>
    </div>
  )
}

// 분석 내용: 요약 → 눈에 띄는 점 → 카테고리별 의견 → 제안 → 만든 시각·모델
function ReportView({ content, createdAt, model }: { content: AiReportContent; createdAt: string | null; model: string | null }) {
  const { summary, highlights, spending, suggestions } = content
  return (
    <div className="flex min-w-0 flex-col gap-5">
      {/* wrap-break-word: 띄어쓰기 없는 긴 글자(주소, 긴 영문)도 칸 끝에서 줄을 바꿔 화면 밖으로 넘치지 않게 한다 */}
      <p className="leading-relaxed wrap-break-word">{summary}</p>

      {/* PC(lg 이상)에서는 두 목록을 나란히, 좁으면 위아래로.
          grid-cols-1 + min-w-0: 격자 칸은 기본으로 "내용 폭보다 좁아지지 않아서" 긴 글자가 칸을 넓혀 버린다.
          min-w-0으로 칸이 화면 폭에 맞춰 줄어들게 하고, 긴 글자는 위의 wrap-break-word로 줄바꿈된다 */}
      <div className="grid grid-cols-1 gap-5 lg:grid-cols-2">
        {highlights.length > 0 && (
          <section className="flex min-w-0 flex-col gap-2">
            <h3 className="text-sm font-semibold">눈에 띄는 점</h3>
            <ul className="flex flex-col gap-2">
              {highlights.map((item, index) => (
                // AI 결과에는 고유 id가 없고 순서가 바뀌지 않아서 index를 key로 쓴다
                <li key={index} className="rounded-lg bg-muted/60 px-3 py-2 text-sm wrap-break-word">
                  <p className="font-medium">{item.title}</p>
                  <p className="text-muted-foreground">{item.detail}</p>
                </li>
              ))}
            </ul>
          </section>
        )}
        {spending.length > 0 && (
          <section className="flex min-w-0 flex-col gap-2">
            <h3 className="text-sm font-semibold">카테고리별 의견</h3>
            <ul className="flex flex-col gap-2">
              {spending.map((item, index) => (
                <li key={index} className="rounded-lg bg-muted/60 px-3 py-2 text-sm wrap-break-word">
                  <p className="font-medium">{item.category}</p>
                  <p className="text-muted-foreground">{item.comment}</p>
                </li>
              ))}
            </ul>
          </section>
        )}
      </div>

      {suggestions.length > 0 && (
        <section className="flex min-w-0 flex-col gap-2">
          <h3 className="text-sm font-semibold">제안</h3>
          <ol className="flex list-decimal flex-col gap-1 pl-5 text-sm">
            {suggestions.map((text, index) => (
              <li key={index} className="wrap-break-word">{text}</li>
            ))}
          </ol>
        </section>
      )}

      {createdAt && (
        <p className="text-xs text-muted-foreground">
          {formatDateTime(createdAt)} 분석{model ? ` · ${model}` : ''}
        </p>
      )}
    </div>
  )
}

export default AiMonthlyAnalysisCard
