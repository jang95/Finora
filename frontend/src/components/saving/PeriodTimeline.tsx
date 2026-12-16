import { formatFullDate, formatRatio } from '@/utils/format'

interface PeriodTimelineProps {
  value: number // 기간 경과(%) — Backend 계산 값 (timeProgress)
  startDate: string
  endDate: string
  startLabel: string // '가입일' 또는 '시작일'
  endLabel: string // '만기일' 또는 '목표일'
}

// 기간 경과 막대: 시작일 ─── 오늘 ─── 만기일.
// 평범한 막대 대신 빗금 무늬로 채우고, 채운 끝에 "오늘" 표시를 붙여 지금 어디쯤인지 바로 보이게 한다.
function PeriodTimeline({ value, startDate, endDate, startLabel, endLabel }: PeriodTimelineProps) {
  const filled = Math.min(Math.max(value, 0), 100)

  return (
    <div className="flex flex-col gap-2">
      <div className="flex items-baseline justify-between text-sm">
        <span className="font-medium text-muted-foreground">기간 경과</span>
        <span className="font-bold text-primary tabular-nums">{formatRatio(value)}</span>
      </div>

      {/* role="progressbar" + aria-value…: 화면낭독기가 "기간 경과 92%" 진행 막대로 읽는다 */}
      <div
        role="progressbar"
        aria-label="기간 경과"
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={Math.round(filled)}
        className="relative h-4 rounded-full bg-primary/10"
      >
        {/* 채운 부분. style의 width만 값에 따라 바뀌므로 인라인 style을 쓴다 (Tailwind 클래스는 빌드 때 정해져서 임의 % 불가).
            bg-[repeating-linear-gradient(...)]: 45도로 기운 줄무늬 배경. 포인트 색 위에 흰색 20% 줄을 6px마다 반복한다.
            Tailwind의 [ ] 안에서는 띄어쓰기 대신 _(밑줄)을 쓴다 */}
        <div
          className="h-full rounded-full bg-primary bg-[repeating-linear-gradient(135deg,transparent_0_6px,rgb(255_255_255/0.22)_6px_12px)] motion-safe:transition-[width] motion-safe:duration-700"
          style={{ width: `${filled}%` }}
        />
        {/* 오늘 표시: 채운 끝 위치에 동그라미. -translate-x-1/2: 동그라미 가운데가 그 위치에 오도록 반만큼 왼쪽으로 */}
        <div
          aria-hidden="true"
          className="absolute top-1/2 size-6 -translate-x-1/2 -translate-y-1/2 rounded-full border-4 border-card bg-primary shadow-md"
          style={{ left: `${filled}%` }}
        />
      </div>

      <div className="flex justify-between gap-4 text-xs text-muted-foreground">
        <span>
          {startLabel} <span className="font-medium text-foreground">{formatFullDate(startDate)}</span>
        </span>
        <span className="text-right">
          {endLabel} <span className="font-medium text-foreground">{formatFullDate(endDate)}</span>
        </span>
      </div>
    </div>
  )
}

export default PeriodTimeline
