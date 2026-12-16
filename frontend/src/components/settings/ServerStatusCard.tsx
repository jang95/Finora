import { useEffect, useState } from 'react'
import { RefreshCw, Server } from 'lucide-react'
import SettingsCard from '@/components/settings/SettingsCard'
import { Button } from '@/components/ui/button'
import { cn } from '@/lib/utils'
import { getServerStatus } from '@/services/healthService'
import type { ServerStatus } from '@/types/health'

// Record<키, 값>: 모든 ServerStatus 값마다 문구가 있어야 한다. 상태가 추가되면 여기서 컴파일 오류로 알려 준다.
// dotClassName: 문구 앞 신호등 점 색. 색만으로 구분하지 않도록 문구를 항상 함께 보여준다
const statusText: Record<ServerStatus, { label: string; className: string; dotClassName: string }> = {
  ok: { label: '정상', className: 'text-foreground', dotClassName: 'bg-income' },
  dbDown: { label: '서버는 응답하지만 DB에 연결되지 않습니다', className: 'text-destructive', dotClassName: 'bg-destructive' },
  serverDown: { label: '서버에 연결할 수 없습니다', className: 'text-destructive', dotClassName: 'bg-destructive' },
}

// Backend·DB 연결 상태 (GET /api/health)
function ServerStatusCard() {
  // null = 확인 중
  const [status, setStatus] = useState<ServerStatus | null>(null)
  const [reloadKey, setReloadKey] = useState(0)

  // 데이터 불러오기 방식은 DashboardPage 설명 참고
  useEffect(() => {
    let ignore = false

    getServerStatus().then((data) => {
      if (!ignore) setStatus(data)
    })

    return () => {
      ignore = true
    }
  }, [reloadKey])

  function recheck() {
    setStatus(null)
    setReloadKey((prev) => prev + 1)
  }

  return (
    <SettingsCard
      icon={Server}
      tone="green"
      title="서버 상태"
      description="Backend와 Database 연결을 확인합니다."
      action={
        <Button variant="outline" onClick={recheck} disabled={status === null}>
          <RefreshCw />
          다시 확인
        </Button>
      }
    >
      {status === null ? (
        <p className="text-muted-foreground">확인 중...</p>
      ) : (
        <p className={cn('flex items-center gap-2 font-medium', statusText[status].className)}>
          <span aria-hidden="true" className={cn('size-2.5 shrink-0 rounded-full', statusText[status].dotClassName)} />
          {statusText[status].label}
        </p>
      )}
    </SettingsCard>
  )
}

export default ServerStatusCard
