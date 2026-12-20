// AI 월간 분석 API 응답 모양 (결정 D38). Backend DTOs/AiDtos.cs와 같은 모양이다.
// DateTime은 JSON에서 ISO 문자열('2026-12-20T05:30:00Z')로 온다 → string
// 값이 null인 속성은 서버가 아예 빼고 보내서(consentedAt 등) ?: 로 "없을 수도 있음"을 표시한다

// 분석을 누가 만드는지 (결정 D39). 서버 설정으로 고른다.
//   local: 이 서버(집 서버)에서 돌아가는 AI(Ollama + Gemma). 데이터가 밖으로 나가지 않는다
//   anthropic: Anthropic의 Claude API. 집계값이 인터넷 너머 Anthropic으로 간다
// [문자열 리터럴 유니언] 'local' | 'anthropic' = "이 두 글자 중 하나만" 허용하는 타입. 오타('locl')를 TypeScript가 잡아준다
//   (C#이라면 enum으로 만들 것을, TS에서는 문자열 그대로 쓰면서 값의 범위만 좁힌다)
export type AiProvider = 'local' | 'anthropic'

// GET /api/ai/status — 버튼·안내를 고를 때 쓴다
export interface AiStatus {
  // 서버에 AI 분석이 설정됐는지(local: Ollama 주소, anthropic: API 키). false면 분석 만들기가 꺼져 있다 (관리자가 설정해야 함)
  configured: boolean
  provider: AiProvider
  // 이 사용자가 지금 분석을 만들고 있는 달 (없으면 null). 서버는 한 사람당 한 번에 하나만 만든다 →
  // 다른 달이 만드는 중이면 화면이 버튼을 미리 잠그고 안내한다 (AiMonthlyAnalysisCard)
  // (null이면 서버가 속성을 빼고 보낼 수 있어서 ?:로 둔다 — 맨 위 설명 참고)
  generating?: { year: number; month: number } | null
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

// 그 달 분석의 "마지막 요청" 상태 (결정 D39). 분석은 서버가 뒤에서 몇 분 동안 만든다.
//   generating: 만드는 중 / completed: 다 만듦 / failed: 실패 (errorMessage에 이유)
export type AiReportStatus = 'generating' | 'completed' | 'failed'

// GET/POST /api/ai/reports/{year}/{month}
// POST는 다 만들 때까지 기다리지 않고 바로 이 모양(status 'generating')을 돌려준다 → 화면이 GET으로 주기적으로 확인한다
export interface AiReport {
  year: number
  month: number
  status: AiReportStatus
  // 마지막으로 "성공한" 분석. 다시 분석하는 중이거나 실패해도 이전 성공 결과는 남아 있다 (처음이면 null)
  report: AiReportContent | null
  // report를 만든 모델·시각 (report가 null이면 null). 모델 예: gemma4:12b, claude-opus-5-5
  model: string | null
  createdAt: string | null
  // 마지막으로 분석을 요청한 시각 (UTC). "몇 분째 분석 중"을 계산할 때 쓴다
  requestedAt: string
  // status가 failed일 때만: 구분 값(ai_timeout 등)과 화면에 그대로 보여줄 한국어 문구
  errorCode: string | null
  errorMessage: string | null
}
