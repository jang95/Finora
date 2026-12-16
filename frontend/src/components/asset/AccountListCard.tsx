import { ChevronRight } from 'lucide-react'
import { ACCOUNT_TYPE_STYLES } from '@/components/asset/accountTypeStyles'
import MoneyText from '@/components/common/MoneyText'
import { Card, CardHeader, CardTitle } from '@/components/ui/card'
import { TONE_CLASSES } from '@/lib/tones'
import { cn } from '@/lib/utils'
import { ACCOUNT_TYPE_LABELS, type Account } from '@/types/asset'
import { formatFullDate } from '@/utils/format'

interface AccountListCardProps {
  title: string
  accounts: Account[]
  onSelect: (account: Account) => void // 줄을 누르면 부르는 함수 (수정 창 열기)
}

// 계좌 목록 카드. "사용 중"과 "사용 안 함"에 같은 모양을 두 번 쓴다.
function AccountListCard({ title, accounts, onSelect }: AccountListCardProps) {
  return (
    <Card className="gap-0 py-0">
      {/* 머리글 띠: 통계 위젯처럼 옅은 포인트 색 바탕으로 내용과 구분한다 */}
      <CardHeader className="border-b bg-primary/10 py-3">
        <CardTitle className="text-base font-semibold">
          {title} <span className="text-primary">{accounts.length}</span>
        </CardTitle>
      </CardHeader>
      <ul className="divide-y">
        {accounts.map((account) => {
          const { icon: Icon, tone } = ACCOUNT_TYPE_STYLES[account.type]
          return (
            <li key={account.id}>
              {/* 줄 전체가 버튼이라 어디를 눌러도 수정 창이 열린다. 키보드(Tab, Enter)로도 쓸 수 있다 */}
              <button
                type="button"
                onClick={() => onSelect(account)}
                className="flex w-full cursor-pointer items-center gap-3 px-4 py-3.5 text-left transition-colors hover:bg-primary/5 focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none focus-visible:ring-inset"
              >
                <span
                  aria-hidden="true"
                  className={cn('flex size-11 shrink-0 items-center justify-center rounded-xl', TONE_CLASSES[tone])}
                >
                  <Icon className="size-5" />
                </span>
                {/* 모바일: 이름 아래에 잔액 / sm 이상: 오른쪽 끝에 잔액 (긴 이름과 큰 금액이 겹치지 않게) */}
                <span className="flex min-w-0 flex-1 flex-col gap-1 sm:flex-row sm:items-center sm:justify-between sm:gap-4">
                  <span className="flex min-w-0 flex-col">
                    <span className="truncate font-semibold">{account.name}</span>
                    <span className="text-sm text-muted-foreground">
                      {ACCOUNT_TYPE_LABELS[account.type]} · {formatFullDate(account.openingDate)} 기준
                    </span>
                  </span>
                  {/* 마이너스 잔액은 갚을 돈이라 지출과 같은 빨강 (부호 -도 함께 보인다) */}
                  <MoneyText
                    amount={account.balance}
                    tone={account.balance < 0 ? 'expense' : undefined}
                    className="text-lg font-bold tracking-tight [overflow-wrap:anywhere] sm:shrink-0"
                  />
                </span>
                <ChevronRight aria-hidden="true" className="size-5 shrink-0 text-muted-foreground" />
              </button>
            </li>
          )
        })}
      </ul>
    </Card>
  )
}

export default AccountListCard
