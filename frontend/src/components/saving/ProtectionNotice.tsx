import { ShieldAlert } from 'lucide-react'
import MoneyText from '@/components/common/MoneyText'
import { Card, CardContent } from '@/components/ui/card'
import { TONE_CLASSES } from '@/lib/tones'
import { cn } from '@/lib/utils'
import type { ProtectionWarning } from '@/types/saving'
import { formatMoneyCompact } from '@/utils/format'

// 예금자보호 안내: 한 금융기관에 한도(1억 원)를 넘게 맡겼을 때만 보인다.
// 잘못된 입력이 아니라 알아두면 좋은 정보라서 빨강(오류) 대신 노랑을 쓴다. 저금 목록과 상세에서 같이 쓴다.
function ProtectionNotice({ warnings }: { warnings: ProtectionWarning[] }) {
  // 컴포넌트가 null을 돌려주면 화면에 아무것도 그리지 않는다
  if (warnings.length === 0) return null

  return (
    <Card className="ring-chart-4/50 dark:ring-chart-4/50">
      <CardContent className="flex items-start gap-3">
        <span aria-hidden="true" className={cn('flex size-10 shrink-0 items-center justify-center rounded-xl', TONE_CLASSES.yellow)}>
          <ShieldAlert className="size-5" />
        </span>
        <div className="flex min-w-0 flex-col gap-2">
          <h2 className="font-semibold">예금자보호 한도를 넘었어요</h2>
          <ul className="flex flex-col gap-1 text-sm">
            {warnings.map((w) => (
              <li key={w.bankName} className="flex flex-wrap gap-x-2">
                <span className="font-medium [overflow-wrap:anywhere]">{w.bankName}</span>
                <span>
                  합계 <MoneyText amount={w.balance} className="font-semibold" />
                </span>
                <span>
                  (한도보다 <MoneyText amount={w.excess} className="font-semibold" /> 많음)
                </span>
              </li>
            ))}
          </ul>
          {/* 한도는 모든 기관이 같아서 첫 번째 것을 쓴다 */}
          <p className="text-xs text-muted-foreground">
            예금자보호는 금융기관 한 곳마다 원금과 이자를 합쳐 {formatMoneyCompact(warnings[0].limit)} 원까지입니다. 여기에 적은 저금만
            더한 금액이고, 상품에 따라 보호 대상이 아닐 수 있습니다.
          </p>
        </div>
      </CardContent>
    </Card>
  )
}

export default ProtectionNotice
