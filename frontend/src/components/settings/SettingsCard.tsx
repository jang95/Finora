import type { ReactNode } from 'react'
import type { LucideIcon } from 'lucide-react'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { TONE_CLASSES, type Tone } from '@/lib/tones'
import { cn } from '@/lib/utils'

interface SettingsCardProps {
  icon: LucideIcon
  tone: Tone
  title: string
  description?: ReactNode
  // 머리글 오른쪽 끝에 두는 버튼 등 (없어도 된다)
  action?: ReactNode
  children?: ReactNode
}

// 설정 화면 카드의 공통 껍데기: 색 아이콘 배지 + 제목·설명 + (오른쪽 버튼) + 내용.
// 통계의 WidgetCard처럼, 카드마다 같은 머리글을 반복해서 쓰지 않으려고 한곳에 모았다.
function SettingsCard({ icon: Icon, tone, title, description, action, children }: SettingsCardProps) {
  return (
    <Card>
      <CardHeader className="flex flex-row items-center gap-3">
        <span
          aria-hidden="true"
          className={cn('flex size-10 shrink-0 items-center justify-center rounded-xl', TONE_CLASSES[tone])}
        >
          <Icon className="size-5" />
        </span>
        {/* min-w-0 flex-1: 남는 폭을 차지해 버튼을 오른쪽 끝으로 밀고, 글자가 길면 줄바꿈되게 한다 */}
        <div className="flex min-w-0 flex-1 flex-col gap-0.5">
          <CardTitle>{title}</CardTitle>
          {description && <CardDescription className="break-words">{description}</CardDescription>}
        </div>
        {action && <div className="shrink-0">{action}</div>}
      </CardHeader>
      {children && <CardContent>{children}</CardContent>}
    </Card>
  )
}

export default SettingsCard
