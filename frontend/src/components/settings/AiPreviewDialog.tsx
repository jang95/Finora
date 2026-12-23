import { useQuery } from '@tanstack/react-query'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog'
import { aiPreviewQueryKey, getAiPreview } from '@/services/aiService'
import type { AiProvider } from '@/types/ai'
import type { YearMonth } from '@/utils/yearMonth'

interface AiPreviewDialogProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  // 어느 달 분석에 넘길 데이터를 볼지
  target: YearMonth
  // 어느 AI가 분석하는지 (상태를 아직 못 불러왔으면 undefined). 설명 문구만 바뀐다
  provider?: AiProvider
}

// "AI에 넘기는 데이터 미리보기" 팝업 (결정 D38, D39).
// 서버가 실제로 AI(집 서버의 Gemma 또는 Claude API)에 넘기는 JSON과 같은 내용을 보기 좋게 줄을 맞춰(pretty-print) 보여준다.
// 동의하기 전에 무엇을 넘기는지 직접 확인할 수 있게 하는 것이 목적이다.
function AiPreviewDialog({ open, onOpenChange, target, provider }: AiPreviewDialogProps) {
  const previewQuery = useQuery({
    queryKey: aiPreviewQueryKey(target.year, target.month),
    queryFn: () => getAiPreview(target.year, target.month),
    // 팝업이 열렸을 때만 불러온다 (enabled 설명은 DailyExpenseWidget 참고)
    enabled: open,
    // 거래를 고치면 내용이 바뀌므로 열 때마다 새로 불러온다 (캐시를 "바로 낡은 것"으로 본다)
    staleTime: 0,
  })

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      {/* max-h + overflow: 작은 화면에서 팝업이 길면 안에서 스크롤 (StockFormDialog와 같음). sm:max-w-2xl: PC에서는 JSON이 덜 접히게 넓게 */}
      <DialogContent className="max-h-[90svh] overflow-y-auto sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>AI에 넘기는 데이터 미리보기</DialogTitle>
          <DialogDescription>
            {target.year}년 {target.month}월 분석에 AI가 받는 내용 그대로입니다.
            {provider === 'local' && ' 이 서버 안의 AI가 읽고, 서버 밖으로 보내지 않습니다.'}
            {provider === 'anthropic' && ' 분석할 때 Anthropic의 Claude API로 보냅니다.'}
            {' '}금액은 모두 원 단위 합계이고, 거래 메모·계좌·종목·저금 이름은 들어가지 않습니다.
          </DialogDescription>
        </DialogHeader>
        {/* 항목 설명 한 줄. 영어 이름이 무엇인지 알려준다 */}
        <p className="text-xs text-muted-foreground">
          months: 최근 6개월 수입·지출·저축률·저금 · categories: 대분류별 지출 · weekdayAverages: 요일별 평균 지출 · assets: 달 말 자산 합계 · investment: 투자 수익률
        </p>
        {previewQuery.error ? (
          <p role="alert" className="text-sm text-destructive">
            {previewQuery.error.message}
          </p>
        ) : previewQuery.data === undefined ? (
          <p className="text-sm text-muted-foreground">불러오는 중...</p>
        ) : (
          // <pre>: 줄바꿈·들여쓰기를 그대로 보여주는 태그. JSON.stringify(값, null, 2) = 2칸 들여쓰기로 줄을 맞춘 문자열.
          // overflow-x-auto: 긴 줄은 가로 스크롤. tabIndex={0}: 키보드로도 이 상자에 들어와 스크롤할 수 있게 한다
          <pre
            tabIndex={0}
            aria-label="AI에 넘기는 JSON"
            className="max-h-[55svh] overflow-auto rounded-lg border bg-muted p-3 font-mono text-xs leading-relaxed text-foreground"
          >
            {JSON.stringify(previewQuery.data, null, 2)}
          </pre>
        )}
      </DialogContent>
    </Dialog>
  )
}

export default AiPreviewDialog
