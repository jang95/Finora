// AI 월간 분석 API 응답 모양 (결정 D38). Backend DTOs/AiDtos.cs와 같은 모양이다.
// DateTime은 JSON에서 ISO 문자열('2026-12-20T05:30:00Z')로 온다 → string
// 값이 null인 속성은 서버가 아예 빼고 보내서(consentedAt 등) ?: 로 "없을 수도 있음"을 표시한다

// GET /api/ai/status — 버튼·안내를 고를 때 쓴다
export interface AiStatus {
  // 서버에 Claude API 키가 설정됐는지. false면 분석 만들기가 꺼져 있다 (관리자가 설정해야 함)
  configured: boolean
  // 이 사용자가 동의했는지, 언제 했는지
  consented: boolean
  consentedAt?: string | null
  // 하루 분석 횟수 제한과 오늘 쓴 횟수 (실패한 요청도 센다)
  dailyLimit: number
  usedToday: number
}

// GET/PUT /api/ai/consent
export interface AiConsent {
  enabled: boolean
  consentedAt?: string | null
}

export interface AiHighlight {
  title: string
  detail: string
}

export interface AiSpendingComment {
  category: string
  comment: string
}

// AI가 만든 분석 내용 (Backend가 한 번 검사·정리한 것)
export interface AiReportContent {
  summary: string
  highlights: AiHighlight[]
  spending: AiSpendingComment[]
  suggestions: string[]
}

// GET/POST /api/ai/reports/{year}/{month}
export interface AiReport {
  year: number
  month: number
  // 분석에 쓴 모델 이름 (예: claude-opus-5-5)
  model: string
  createdAt: string
  report: AiReportContent
}
