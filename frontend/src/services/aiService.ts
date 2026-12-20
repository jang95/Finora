import { ApiError, apiRequest } from '@/services/api'
import type { AiConsent, AiReport, AiStatus } from '@/types/ai'

// AI 월간 분석 API (결정 D38). 집계값만 보내고, 버튼을 누를 때만, 사용자가 동의했을 때만 분석한다.

// query key. 모두 'ai'로 시작하게 해서, 동의를 끄면 ['ai']로 시작하는 것을 한꺼번에 다시 불러올 수 있다.
//   invalidateQueries({ queryKey: ['ai', 'reports'] })처럼 "앞부분"만 주면 그 뒤가 무엇이든(모든 달) 함께 낡은 것으로 표시된다
export const aiStatusQueryKey = ['ai', 'status'] as const
export const aiConsentQueryKey = ['ai', 'consent'] as const
export const aiReportsQueryKey = ['ai', 'reports'] as const
export const aiReportQueryKey = (year: number, month: number) => ['ai', 'reports', year, month] as const
export const aiPreviewsQueryKey = ['ai', 'preview'] as const
export const aiPreviewQueryKey = (year: number, month: number) => ['ai', 'preview', year, month] as const
// 분석 만들기 mutation의 이름표. 화면을 떠났다 돌아와도 "지금 만드는 중인지"를 이 이름으로 찾는다 (AiMonthlyAnalysisCard 참고)
export const aiGenerateMutationKey = ['ai', 'generate'] as const

export async function getAiStatus(): Promise<AiStatus> {
  return apiRequest<AiStatus>('/api/ai/status')
}

export async function getAiConsent(): Promise<AiConsent> {
  return apiRequest<AiConsent>('/api/ai/consent')
}

// 동의 켜기/끄기. 끄면 서버가 저장된 AI 분석을 모두 지운다
export async function setAiConsent(enabled: boolean): Promise<AiConsent> {
  return apiRequest<AiConsent>('/api/ai/consent', { method: 'PUT', body: { enabled } })
}

// 저장된 분석. 아직 만든 적이 없으면 서버가 404를 준다 → 오류가 아니라 "없음"(null)으로 바꿔서 돌려준다.
// 화면은 null이면 "AI 분석 만들기" 버튼을 보여준다. 다른 오류(500 등)는 그대로 던진다
export async function getAiReport(year: number, month: number): Promise<AiReport | null> {
  try {
    return await apiRequest<AiReport>(`/api/ai/reports/${year}/${month}`)
  } catch (error) {
    // instanceof: error가 ApiError로 만든 값인지 확인한다 (C#의 `error is ApiError`와 같다)
    if (error instanceof ApiError && error.status === 404) return null
    throw error
  }
}

// 분석 만들기 (이미 있으면 새로 만들어 덮어쓴다). Claude API를 부르므로 수십 초 걸릴 수 있다
export async function generateAiReport(year: number, month: number): Promise<AiReport> {
  return apiRequest<AiReport>(`/api/ai/reports/${year}/${month}`, { method: 'POST' })
}

// AI에 보내는 입력 그대로 (동의 전에도 볼 수 있다). 모양을 화면에서 따지지 않고 그대로 보여주기만 해서 unknown으로 받는다.
// [unknown] "무엇인지 모르는 값". any와 달리 확인 없이 속성을 꺼내 쓰면 TypeScript가 막는다 (C#의 object와 비슷)
export async function getAiPreview(year: number, month: number): Promise<unknown> {
  return apiRequest<unknown>(`/api/ai/reports/${year}/${month}/preview`)
}
