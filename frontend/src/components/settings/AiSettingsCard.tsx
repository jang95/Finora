import { useRef, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { FileSearch, Sparkles } from 'lucide-react'
import AiPreviewDialog from '@/components/settings/AiPreviewDialog'
import SettingsCard from '@/components/settings/SettingsCard'
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from '@/components/ui/alert-dialog'
import { Button } from '@/components/ui/button'
import { Label } from '@/components/ui/label'
import { Switch } from '@/components/ui/switch'
import {
  aiConsentQueryKey,
  aiPreviewsQueryKey,
  aiReportsQueryKey,
  aiStatusQueryKey,
  getAiConsent,
  getAiStatus,
  setAiConsent,
} from '@/services/aiService'
import { formatDateTime } from '@/utils/format'
import { addMonths, getThisMonth } from '@/utils/yearMonth'

// 설정 화면 "AI 분석" 카드 (결정 D38, D39): 무엇을 어느 AI에 넘기는지 설명 + 넘기는 데이터 미리보기 + 사용 동의 스위치.
// 동의는 사용자마다 따로다 (가족 중 한 명이 켜도 다른 사람 데이터는 나가지 않는다).
function AiSettingsCard() {
  const queryClient = useQueryClient()
  const statusQuery = useQuery({ queryKey: aiStatusQueryKey, queryFn: getAiStatus })
  const consentQuery = useQuery({ queryKey: aiConsentQueryKey, queryFn: getAiConsent })

  // 미리보기 팝업과 "동의 끄기" 확인 창이 열렸는지
  const [isPreviewOpen, setIsPreviewOpen] = useState(false)
  const [isConfirmOffOpen, setIsConfirmOffOpen] = useState(false)

  // 미리보기는 지난달(가장 최근에 끝난 달) 기준. 이번 달은 아직 진행 중이라 숫자가 덜 찼다
  const previewTarget = addMonths(getThisMonth(), -1)

  // 동의 켜기/끄기 (useMutation 설명은 StatisticsPage 참고).
  // 성공하면 상태(동의 여부)·동의를 다시 불러온다.
  // 끈 경우(enabled = false)에는 서버가 저장된 분석을 모두 지웠으므로, 분석·미리보기 캐시를 아예 버린다.
  //   [invalidate vs remove] invalidate = "낡음" 표시만 한다 → 다시 불러오기 전까지 옛 값이 화면에 그대로 보인다.
  //   remove = 캐시에서 삭제한다 → 지운 분석이 동의를 다시 켰을 때 잠깐 다시 보이는 일이 없다 (SavingDetailPage의 removeQueries 참고)
  // onSuccess에서 Promise를 돌려주면(return) 다시 불러오기가 끝날 때까지 isPending이 true로 남는다
  const consentMutation = useMutation({
    mutationFn: setAiConsent,
    onSuccess: (_result, enabled) => {
      if (!enabled) {
        queryClient.removeQueries({ queryKey: aiReportsQueryKey })
        queryClient.removeQueries({ queryKey: aiPreviewsQueryKey })
      }
      return Promise.all([
        queryClient.invalidateQueries({ queryKey: aiStatusQueryKey }),
        queryClient.invalidateQueries({ queryKey: aiConsentQueryKey }),
      ])
    },
  })

  // 확인 창이 닫힌 뒤 키보드 초점을 돌려줄 곳 (스위치). useRef 설명은 StockFormDialog 참고
  const switchRef = useRef<HTMLButtonElement>(null)

  const consent = consentQuery.data
  const status = statusQuery.data

  // 스위치를 눌렀을 때. 켜기는 바로 보내고, 끄기는 저장된 분석이 지워지므로 한 번 더 묻는다
  // 보내는 중에는 무시한다. 스위치를 disabled로 잠그면 초점이 사라져서(확인 창이 닫힐 때 돌려줄 수 없음) 대신 여기서 막는다
  function handleToggle(checked: boolean) {
    if (consentMutation.isPending) return
    if (checked) consentMutation.mutate(true)
    else setIsConfirmOffOpen(true)
  }

  return (
    <SettingsCard
      icon={Sparkles}
      tone="primary"
      title="AI 분석"
      description="통계 화면에서 한 달 가계부를 AI가 요약하고 의견을 줍니다."
    >
      <div className="flex flex-col gap-4">
        {/* 무엇을 어디로 넘기는지. 동의하기 전에 읽어야 하는 내용이라 짧은 목록으로 또렷하게.
            어느 AI가 분석하는지(provider, 결정 D39)에 따라 "밖으로 나가는지"가 달라서 첫 줄을 나눈다.
            상태를 불러오는 동안에는 틀린 안내를 잠깐이라도 보여주지 않도록 중립 문구를 같은 자리에 둔다 (나중에 줄이 끼어들며 밀리지 않게) */}
        <ul className="flex list-disc flex-col gap-1 pl-5 text-sm text-muted-foreground">
          {statusQuery.isPending && <li>분석하는 AI를 확인하는 중...</li>}
          {status?.provider === 'local' && (
            <li>
              분석은 <span className="font-medium text-foreground">Finora 서버 안에서 돌아가는 AI(Gemma)</span>가 합니다.
              데이터가 이 서버 밖으로 나가지 않습니다.
            </li>
          )}
          {status?.provider === 'anthropic' && (
            <li>
              분석 버튼을 누를 때만 <span className="font-medium text-foreground">Anthropic의 Claude API</span>로 데이터를 보냅니다.
            </li>
          )}
          <li>AI에 넘기는 것: 월별 수입·지출 합계, 카테고리(대분류)별 지출 합계, 자산 합계 같은 집계값만</li>
          <li>넘기지 않는 것: 거래 메모, 개별 거래, 계좌·종목·저금·금융기관 이름</li>
          <li>분석 결과는 이 서버에만 저장되고, 동의를 끄면 저장된 분석이 모두 삭제됩니다.</li>
        </ul>

        {/* 관리자가 AI를 설정하지 않은 서버(API 키·AI 서버 주소 없음). 동의는 미리 켜 둘 수 있게 막지 않는다
            (동의 자체로는 아무것도 보내지 않고, 설정되면 바로 쓸 수 있다) */}
        {status !== undefined && !status.configured && (
          <p className="rounded-lg border border-dashed px-3 py-2 text-sm text-muted-foreground">
            관리자가 아직 이 서버에 AI 분석을 설정하지 않아 지금은 분석을 만들 수 없습니다. 동의는 미리 해 둘 수 있습니다.
          </p>
        )}

        <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
          {/* [Label htmlFor + id] 글자를 눌러도 스위치가 켜지고, 화면 낭독기가 스위치 이름을 "AI 분석 사용에 동의"로 읽는다 */}
          <div className="flex items-center gap-3">
            <Switch
              ref={switchRef}
              id="ai-consent"
              checked={consent?.enabled ?? false}
              onCheckedChange={handleToggle}
              disabled={consent === undefined}
              aria-busy={consentMutation.isPending}
              aria-describedby="ai-consent-state"
            />
            <div className="flex flex-col">
              <Label htmlFor="ai-consent" className="cursor-pointer">
                AI 분석 사용에 동의
              </Label>
              <span id="ai-consent-state" className="text-xs text-muted-foreground">
                {consent === undefined
                  ? '불러오는 중...'
                  : consent.enabled && consent.consentedAt
                    ? `${formatDateTime(consent.consentedAt)}에 동의함`
                    : '동의하지 않음'}
              </span>
            </div>
          </div>
          <Button type="button" variant="outline" onClick={() => setIsPreviewOpen(true)}>
            <FileSearch />
            AI에 넘기는 데이터 미리보기
          </Button>
        </div>

        {(consentQuery.error || consentMutation.error) && (
          <p role="alert" className="text-sm text-destructive">
            {(consentMutation.error ?? consentQuery.error)?.message}
          </p>
        )}
      </div>

      <AiPreviewDialog open={isPreviewOpen} onOpenChange={setIsPreviewOpen} target={previewTarget} provider={status?.provider} />

      {/* 동의 끄기 확인 창. AlertDialog 설명은 TransactionFormDialog 참고.
          여기서는 Trigger 버튼 대신 open/onOpenChange로 직접 연다 (스위치를 끄려는 순간 열어야 해서).
          취소하면 스위치는 켜진 그대로다 (checked가 서버 값을 따르고, 아직 아무것도 보내지 않았으므로) */}
      <AlertDialog open={isConfirmOffOpen} onOpenChange={setIsConfirmOffOpen}>
        {/* onCloseAutoFocus: 창이 닫힐 때 원래는 "창을 연 Trigger"로 초점을 돌린다. 여기는 Trigger가 없어서
            기본 동작을 막고(preventDefault) 스위치로 직접 돌려준다 → 키보드 사용자가 제자리에서 이어서 쓸 수 있다 */}
        <AlertDialogContent
          onCloseAutoFocus={(event) => {
            event.preventDefault()
            switchRef.current?.focus()
          }}
        >
          <AlertDialogHeader>
            <AlertDialogTitle>AI 분석 동의를 끌까요?</AlertDialogTitle>
            <AlertDialogDescription>
              지금까지 저장된 AI 분석이 모두 삭제되고 되돌릴 수 없습니다. 다시 쓰려면 동의를 켜고 새로 분석해야 합니다.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>취소</AlertDialogCancel>
            <AlertDialogAction variant="destructive" onClick={() => consentMutation.mutate(false)}>
              동의 끄고 삭제
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </SettingsCard>
  )
}

export default AiSettingsCard
