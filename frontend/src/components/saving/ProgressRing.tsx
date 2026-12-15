import { cn } from '@/lib/utils'
import { formatRatio } from '@/utils/format'

interface ProgressRingProps {
  value: number // 진행률(%). 100을 넘을 수 있다 (목표 초과)
  label: string // 링 가운데 비율 아래에 쓰는 이름 (예: '목표 달성')
  className?: string
}

// 원형 게이지: 목표 대비 진행률 하나를 크게 보여준다 (UI UX Pro Max 추천: "목표가 있는 KPI 하나 → 게이지").
// 저금 상세 대표 카드(포인트 색 바탕) 위에 놓이므로 색은 currentColor(부모 글자색)를 따른다.
//
// [SVG] 그림을 좌표로 그리는 HTML 태그. <circle>은 원, stroke는 테두리 선.
//   원 둘레(2πr)만큼 길이의 점선을 만들고(strokeDasharray), 시작점을 밀어서(strokeDashoffset)
//   "둘레의 n%만 칠한 원"을 만든다. 진행률 원형 막대를 만드는 흔한 방법이다
const RADIUS = 52
const CIRCUMFERENCE = 2 * Math.PI * RADIUS

function ProgressRing({ value, label, className }: ProgressRingProps) {
  // 100%를 넘으면 원은 꽉 채우고, 글자로 실제 비율(120% 등)을 보여준다
  const filled = Math.min(Math.max(value, 0), 100)
  const offset = CIRCUMFERENCE * (1 - filled / 100)

  return (
    // role="img" + aria-label: 그림 전체를 "목표 달성 40%" 한 문장으로 읽어준다
    <div role="img" aria-label={`${label} ${formatRatio(value)}`} className={cn('relative size-32 shrink-0 sm:size-40', className)}>
      {/* viewBox 0 0 120 120: 그림 좌표 크기. 실제 크기는 바깥 div(size-32/40)에 맞춰 늘어난다.
          -rotate-90: 원의 시작점을 3시 방향 → 12시 방향으로 돌린다 */}
      <svg viewBox="0 0 120 120" className="size-full -rotate-90" aria-hidden="true">
        {/* 바탕 원 (전체 길이). opacity-20: 같은 색을 옅게 */}
        <circle cx="60" cy="60" r={RADIUS} fill="none" stroke="currentColor" strokeWidth="10" className="opacity-20" />
        {/* 진행 원. strokeLinecap="round": 끝을 둥글게.
            motion-safe:transition-…: "동작 줄이기" 설정이 아니면 채워지는 모습을 부드럽게 */}
        <circle
          cx="60"
          cy="60"
          r={RADIUS}
          fill="none"
          stroke="currentColor"
          strokeWidth="10"
          strokeLinecap="round"
          strokeDasharray={CIRCUMFERENCE}
          strokeDashoffset={offset}
          className="motion-safe:transition-[stroke-dashoffset] motion-safe:duration-700"
        />
      </svg>
      {/* absolute inset-0: 원 위에 겹쳐서 가운데에 글자를 둔다 */}
      <div className="absolute inset-0 flex flex-col items-center justify-center" aria-hidden="true">
        <span className="text-2xl font-bold tracking-tight tabular-nums sm:text-3xl">{formatRatio(value)}</span>
        <span className="text-xs font-medium opacity-80">{label}</span>
      </div>
    </div>
  )
}

export default ProgressRing
