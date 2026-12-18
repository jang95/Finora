import { Link } from 'react-router'
import MoneyText from '@/components/common/MoneyText'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Progress } from '@/components/ui/progress'
import { formatFullDate, formatRatio } from '@/utils/format'
import { KIND_ICONS } from '@/components/saving/kindIcons'
import { PAYMENT_TYPE_LABELS, SAVING_KIND_LABELS, type Saving } from '@/types/saving'

interface SavingCardProps {
  saving: Saving
}

// 저금 목록의 카드 하나: 이름·종류·금융기관, 현재 금액, 진행률, 종류별 핵심 정보 한 줄.
// 숫자는 모두 Backend가 계산해 준 값(balance, calculation)을 표시만 한다.
function SavingCard({ saving }: SavingCardProps) {
  const { calculation: calc } = saving
  const isActive = saving.status === 'Active'
  const KindIcon = KIND_ICONS[saving.kind]

  // 진행률: 금액 기준이 있으면 그것을, 없으면(예금·자유적립 적금) 기간 기준을 보여준다. 둘 다 없으면 null → 막대를 그리지 않는다.
  // !== undefined로 비교하는 이유: 0%도 값이다. if (calc.amountProgress)로 쓰면 0이 false로 취급돼 빠진다.
  const progress =
    calc.amountProgress !== undefined
      ? { label: '목표 달성', value: calc.amountProgress }
      : calc.timeProgress !== undefined
        ? { label: '기간 경과', value: calc.timeProgress }
        : null

  // 종류 이름. 적금이면 납입 방식도 붙인다 (예: "적금 · 정액")
  const kindLabel =
    saving.kind === 'Installment' && saving.paymentType
      ? `${SAVING_KIND_LABELS[saving.kind]} · ${PAYMENT_TYPE_LABELS[saving.paymentType]}`
      : SAVING_KIND_LABELS[saving.kind]

  // 카드 전체를 상세 화면 링크로 만든다. <a>(Link) 안에는 버튼 같은 다른 "누르는 것"을 넣지 않는다
  return (
    <Link
      to={`/savings/${saving.id}`}
      className="block h-full rounded-xl focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none"
    >
      <Card className="h-full gap-3 transition-colors hover:bg-primary/5">
        {/* 아이콘 배지 + 이름·종류. 배지는 거래 줄(TransactionRow)과 같은 동그라미 모양 */}
        <CardHeader className="flex flex-row items-center gap-3">
          <span
            aria-hidden="true"
            className="flex size-10 shrink-0 items-center justify-center rounded-full bg-primary/10 text-primary"
          >
            <KindIcon className="size-5" />
          </span>
          <div className="flex min-w-0 flex-col gap-0.5">
            <CardTitle className="truncate">{saving.name}</CardTitle>
            <CardDescription className="truncate">
              {kindLabel}
              {saving.bankName && ` · ${saving.bankName}`}
            </CardDescription>
          </div>
        </CardHeader>
        <CardContent className="flex flex-col gap-3">
          <MoneyText amount={saving.balance} className="text-2xl font-bold tracking-tight [overflow-wrap:anywhere]" />

          {/* 진행률·예상 금액은 진행 중일 때만 (완료·보관된 저금은 숨김, SavingDetailPage의 showPlan 설명 참고) */}
          {isActive && progress && (
            <div className="flex flex-col gap-1">
              {/* Progress는 0~100만 그린다. 목표를 넘으면(120%) 막대는 꽉 차고 글자로 실제 비율을 보여준다 */}
              {/* 글자를 막대 위 양 끝에 둔다: 왼쪽 무엇의 진행률인지, 오른쪽 비율(굵게) */}
              <div className="flex items-center justify-between text-xs">
                <span className="text-muted-foreground">{progress.label}</span>
                <span className="font-semibold text-primary">{formatRatio(progress.value)}</span>
              </div>
              <Progress value={Math.min(progress.value, 100)} className="h-2" />
            </div>
          )}

          {isActive && <SavingInfoLine saving={saving} />}
        </CardContent>
      </Card>
    </Link>
  )
}

// 종류별로 가장 궁금한 정보 한 줄
// - 자유저금: 목표 금액, 목표일까지 월 필요액
// - 적금·예금: 만기일, 예상 세후 수령액
function SavingInfoLine({ saving }: SavingCardProps) {
  const { calculation: calc } = saving

  if (saving.kind === 'Free') {
    if (saving.targetAmount === undefined) return null
    return (
      <p className="text-sm text-muted-foreground">
        목표 <MoneyText amount={saving.targetAmount} />
        {calc.monthlyRequired !== undefined && (
          <>
            {' '}
            · 매달 <MoneyText amount={calc.monthlyRequired} /> 필요
          </>
        )}
      </p>
    )
  }

  // 청약: 만기가 없다 → 지금 금리와 오늘 해지하면 받을 금액 (결정 D33)
  if (saving.kind === 'Housing') {
    return (
      <p className="text-sm text-muted-foreground">
        {saving.isYouthHousing ? '청년 주택드림' : '주택청약'}
        {calc.housingRate !== undefined && ` · 금리 ${calc.housingRate}%`}
        {calc.expectedReceive !== undefined && calc.expectedReceive > 0 && (
          <>
            {' '}
            · 오늘 해지 시 <MoneyText amount={calc.expectedReceive} />
          </>
        )}
      </p>
    )
  }

  return (
    <p className="text-sm text-muted-foreground">
      {saving.maturityDate && `만기 ${formatFullDate(saving.maturityDate)}`}
      {/* 아직 넣은 돈이 없으면(자유적립 적금 등) 예상 수령이 0원이라 오해할 수 있어 숨긴다 */}
      {calc.expectedReceive !== undefined && calc.expectedReceive > 0 && (
        <>
          {' '}
          · 예상 수령 <MoneyText amount={calc.expectedReceive} />
        </>
      )}
    </p>
  )
}

export default SavingCard
