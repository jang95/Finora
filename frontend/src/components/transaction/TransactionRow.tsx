import { ArrowDownLeft, ArrowLeftRight, ArrowUpRight } from 'lucide-react'
import MoneyText from '@/components/common/MoneyText'
import { cn } from '@/lib/utils'
import type { Transaction } from '@/types/transaction'
import { formatDate } from '@/utils/format'

interface TransactionRowProps {
  transaction: Transaction
  // 있으면 누를 수 있는 줄(button)이 된다. 대시보드처럼 보기만 하는 곳에서는 넘기지 않는다.
  onClick?: () => void
  // 날짜 묶음 제목이 없는 곳(대시보드 최근 거래)에서는 줄마다 날짜를 보여준다
  showDate?: boolean
}

// 거래 한 줄. 가계부 목록과 대시보드 최근 거래에서 같이 쓴다.
function TransactionRow({ transaction: t, onClick, showDate = false }: TransactionRowProps) {
  const isTransfer = t.type === 'Transfer'
  // 날짜 · 계좌(이체면 보내는→받는) · 메모 중 있는 것만 · 로 이어 붙인다.
  // filter(Boolean): 빈 값(undefined, '')을 걸러낸다
  const detail = [
    showDate && formatDate(t.date),
    isTransfer ? `${t.accountName} → ${t.toAccountName}` : t.accountName,
    t.memo,
  ]
    .filter(Boolean)
    .join(' · ')

  // 종류별 아이콘 배지: 수입 ↙(들어옴, 초록) / 지출 ↗(나감, 빨강) / 이체 ⇄(회색).
  // 색만으로 구분하지 않도록 모양이 다른 아이콘을 함께 쓴다 (색각 이상 배려)
  const Icon = isTransfer ? ArrowLeftRight : t.type === 'Income' ? ArrowDownLeft : ArrowUpRight

  const content = (
    <>
      <span
        aria-hidden="true"
        className={cn(
          'flex size-9 shrink-0 items-center justify-center rounded-full',
          isTransfer
            ? 'bg-muted text-muted-foreground'
            : t.type === 'Income'
              ? 'bg-income/10 text-income'
              : 'bg-expense/10 text-expense',
        )}
      >
        <Icon className="size-4" />
      </span>
      {/* flex-1: 아이콘과 금액 사이의 남는 폭을 모두 차지한다 */}
      <div className="min-w-0 flex-1">
        <p className="flex items-center gap-1.5 font-medium">
          <span className="truncate">{isTransfer ? '이체' : t.categoryName}</span>
          {/* 고정 지출이 자동으로 적은 거래 표시 (결정 D40) */}
          {t.fixedExpenseId !== undefined && (
            <span className="shrink-0 rounded-md bg-primary/10 px-1.5 py-0.5 text-xs text-primary">고정</span>
          )}
        </p>
        {/* truncate: 너무 길면 한 줄에서 ...으로 자른다 (모바일 대비) */}
        <p className="truncate text-sm text-muted-foreground">{detail}</p>
      </div>
      {/* 수입 +, 지출 - 부호를 금액 앞에 붙인다 (가계부 달력과 같은 규칙. 색만으로 구분하지 않기).
          부호까지 같은 색이 되도록 색 클래스는 바깥 span에 주고, MoneyText에는 tone을 넘기지 않는다 */}
      <span
        className={cn(
          'shrink-0 font-semibold tabular-nums',
          t.type === 'Income' && 'text-income',
          t.type === 'Expense' && 'text-expense',
        )}
      >
        {t.type === 'Income' ? '+' : t.type === 'Expense' ? '-' : ''}
        <MoneyText amount={t.amount} />
      </span>
    </>
  )
  const className = 'flex w-full items-center gap-3 px-4 py-3 text-left'

  // 누를 수 있는 것은 div가 아니라 button으로 만든다. 그래야 키보드(Tab, Enter)로도 선택되고 화면낭독기가 "버튼"이라고 읽는다.
  return onClick ? (
    <button type="button" className={`${className} transition-colors hover:bg-primary/5`} onClick={onClick}>
      {content}
    </button>
  ) : (
    <div className={className}>{content}</div>
  )
}

export default TransactionRow
