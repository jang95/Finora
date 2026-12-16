import { ReceiptText } from 'lucide-react'
import MoneyText from '@/components/common/MoneyText'
import TransactionRow from '@/components/transaction/TransactionRow'
import { Card } from '@/components/ui/card'
import type { DailyTransactions, Transaction } from '@/types/transaction'
import { formatDate } from '@/utils/format'

interface DailyTransactionListProps {
  days: DailyTransactions[]
  onSelect: (transaction: Transaction) => void
}

// 날짜별로 묶은 거래 목록. 날짜 제목 줄에 그날 수입/지출 소계를 붙인다.
function DailyTransactionList({ days, onSelect }: DailyTransactionListProps) {
  // 빈 화면도 카드 안에 아이콘과 함께 보여준다. 글자만 덩그러니 있으면 화면이 깨진 것처럼 보인다
  if (days.length === 0) {
    return (
      <Card className="items-center gap-2 py-10 text-center text-sm text-muted-foreground">
        <ReceiptText className="size-8 text-muted-foreground/60" aria-hidden="true" />
        거래 내역이 없습니다.
      </Card>
    )
  }

  return (
    <Card className="gap-0 py-0">
      {/* divide-y: 항목 "사이"에만 선을 긋는다 (마지막 항목 아래는 선 없음) */}
      <ul className="divide-y">
        {/* map: 배열의 각 항목을 화면 요소로 바꾼다. C# LINQ의 Select와 같다.
            key: React가 목록에서 어떤 항목이 추가·삭제·이동됐는지 구분하는 값. 항목마다 고유해야 한다.
              날짜 묶음은 하루에 하나이므로 날짜를, 거래는 id를 쓴다. */}
        {days.map((day) => (
          <li key={day.date}>
            <DayHeader day={day} />
            <ul className="divide-y">
              {day.transactions.map((t) => (
                <li key={t.id}>
                  <TransactionRow transaction={t} onClick={() => onSelect(t)} />
                </li>
              ))}
            </ul>
          </li>
        ))}
      </ul>
    </Card>
  )
}

// 날짜 제목 줄: "10월 7일 (수)"  ···  +수입  -지출 (0원인 쪽은 생략)
// 날짜를 진한 글자로 두어, 긴 목록을 훑을 때 날짜 경계가 눈에 먼저 들어오게 한다
function DayHeader({ day }: { day: DailyTransactions }) {
  return (
    <div className="flex items-center justify-between gap-4 border-b bg-muted px-4 py-2.5 text-xs">
      <span className="text-sm font-semibold">{formatDate(day.date)}</span>
      <span className="flex gap-3 font-medium">
        {day.income > 0 && <span className="text-income">+<MoneyText amount={day.income} /></span>}
        {day.expense > 0 && <span className="text-expense">-<MoneyText amount={day.expense} /></span>}
      </span>
    </div>
  )
}

export default DailyTransactionList
