import { useState, type ReactNode } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { ChevronLeft, Plus } from 'lucide-react'
import { Link, useNavigate, useParams } from 'react-router'
import MoneyText from '@/components/common/MoneyText'
import CloseSavingDialog from '@/components/saving/CloseSavingDialog'
import SavingEntryFormDialog from '@/components/saving/SavingEntryFormDialog'
import SavingFormDialog from '@/components/saving/SavingFormDialog'
import { Button } from '@/components/ui/button'
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Progress } from '@/components/ui/progress'
import { cn } from '@/lib/utils'
import { ApiError } from '@/services/api'
import {
  addSavingEntry,
  closeSaving,
  deleteSaving,
  deleteSavingEntry,
  getSavingDetail,
  savingDetailQueryKey,
  savingsQueryKey,
  updateSaving,
  updateSavingEntry,
  updateSavingStatus,
} from '@/services/savingService'
import { transactionsQueryKey } from '@/services/transactionService'
import {
  ENTRY_TYPE_LABELS,
  PAYMENT_TYPE_LABELS,
  SAVING_KIND_LABELS,
  type CloseSavingInput,
  type Saving,
  type SavingEntry,
  type SavingEntryInput,
  type SavingInput,
  type SavingStatus,
} from '@/types/saving'
import { formatDate, formatFullDate, formatRatio } from '@/utils/format'

// 완료(Completed)는 달성·만기 수령·중도해지를 모두 뜻해서 "달성" 대신 "완료"로 쓴다
const STATUS_LABELS = { Active: '진행 중', Completed: '완료', Archived: '보관' } as const

// 저금 상세 (/savings/:id): 계산 결과 + 기록 목록 + 기록 추가·수정·삭제
// + 저금 수정·삭제, 상태 변경(달성·보관), 만기 수령·중도해지
function SavingDetailPage() {
  // [useNavigate] 코드에서 다른 주소로 이동하는 함수를 돌려준다. 삭제한 뒤 목록으로 돌아갈 때 쓴다
  const navigate = useNavigate()
  // [useParams] 주소의 :id 자리 값을 꺼낸다 (router.tsx의 path: '/savings/:id').
  // 주소에서 온 값은 항상 문자열이라 Number로 바꾼다. 숫자가 아니면 NaN → 아래 enabled로 요청하지 않는다
  const { id } = useParams()
  const savingId = Number(id)
  const queryClient = useQueryClient()

  // 기록 팝업: editingEntry가 null이면 새 기록, 값이 있으면 그 기록 수정 (TransactionsPage와 같은 방식)
  const [isFormOpen, setIsFormOpen] = useState(false)
  const [editingEntry, setEditingEntry] = useState<SavingEntry | null>(null)
  // 저금 수정 팝업, 만기 수령·중도해지 팝업(null이면 닫힘)
  const [isEditOpen, setIsEditOpen] = useState(false)
  const [closeType, setCloseType] = useState<CloseSavingInput['type'] | null>(null)
  // 상태 변경 버튼 처리 중 여부와 실패 문구 (예: 409 "적금·예금은 만기 수령 또는 중도해지로 완료하세요.")
  const [isChangingStatus, setIsChangingStatus] = useState(false)
  const [actionError, setActionError] = useState('')

  const detailQuery = useQuery({
    queryKey: savingDetailQueryKey(savingId),
    queryFn: () => getSavingDetail(savingId),
    // enabled: false면 요청을 보내지 않는다. /savings/abc 같은 잘못된 주소 대비
    enabled: Number.isInteger(savingId),
  })

  // 기록이 바뀌면 이 상세뿐 아니라 목록·합계(['savings'] 아래 전부)도 낡은 데이터가 된다.
  // 이자 기록은 가계부 수입도 함께 만들거나 지우므로 ['transactions']도 invalidate한다 (가계부·대시보드·통계가 다시 불러옴)
  async function refresh() {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: savingsQueryKey }),
      queryClient.invalidateQueries({ queryKey: transactionsQueryKey }),
    ])
  }

  function openAddForm() {
    setEditingEntry(null)
    setIsFormOpen(true)
  }

  function openEditForm(entry: SavingEntry) {
    setEditingEntry(entry)
    setIsFormOpen(true)
  }

  async function handleSubmit(input: SavingEntryInput) {
    if (editingEntry === null) await addSavingEntry(savingId, input)
    else await updateSavingEntry(savingId, editingEntry.id, input)
    setIsFormOpen(false)
    await refresh()
  }

  async function handleDelete() {
    if (editingEntry === null) return
    await deleteSavingEntry(savingId, editingEntry.id)
    setIsFormOpen(false)
    await refresh()
  }

  async function handleUpdateSaving(input: SavingInput) {
    await updateSaving(savingId, input)
    setIsEditOpen(false)
    await refresh()
  }

  async function handleDeleteSaving() {
    await deleteSaving(savingId)
    // 먼저 목록으로 이동한다. 이 화면에 남아 있으면 invalidate된 상세를 다시 불러오다가 404가 나기 때문이다.
    // removeQueries: 지운 저금의 상세 캐시는 다시 쓸 일이 없으니 버린다
    navigate('/savings')
    queryClient.removeQueries({ queryKey: savingDetailQueryKey(savingId) })
    await refresh()
  }

  async function handleClose(input: CloseSavingInput) {
    await closeSaving(savingId, input)
    setCloseType(null)
    await refresh()
  }

  // 상태 변경 버튼 (달성 / 다시 진행 / 보관 / 보관 해제). 팝업이 없어서 실패 문구를 화면에 직접 보여준다
  async function changeStatus(status: SavingStatus) {
    setActionError('')
    setIsChangingStatus(true)
    try {
      await updateSavingStatus(savingId, status)
      await refresh()
    } catch (err) {
      setActionError(err instanceof Error ? err.message : '상태를 바꾸지 못했습니다.')
    } finally {
      setIsChangingStatus(false)
    }
  }

  if (!Number.isInteger(savingId) || detailQuery.error) {
    // 404(없거나 남의 저금)는 Backend가 문구 없이 보내서 api.ts의 기본 문구("잠시 후 다시 시도")가 들어 있다.
    // 다시 시도해도 소용없으므로 여기서 맞는 문구로 바꾼다.
    // instanceof: 이 오류가 ApiError 클래스로 만든 것인지 확인한다 (C#의 is와 같다). 맞으면 그 안에서 status를 쓸 수 있다
    const error = detailQuery.error
    const message =
      error === null || (error instanceof ApiError && error.status === 404) ? '저금을 찾을 수 없습니다.' : error.message
    return (
      <div className="flex flex-col gap-4">
        <BackLink />
        <p role="alert" className="text-destructive">
          {message}
        </p>
      </div>
    )
  }
  if (detailQuery.data === undefined) {
    return <p className="text-muted-foreground">불러오는 중...</p>
  }

  const { saving, entries } = detailQuery.data
  const isActive = saving.status === 'Active'
  const isFree = saving.kind === 'Free'
  // 기존 금액(Opening) 기록. 저금 수정 폼의 "지금까지 넣은 금액" 칸을 채운다
  // find: 조건에 맞는 첫 번째 요소, 없으면 undefined (C# LINQ의 FirstOrDefault)
  const openingAmount = entries.find((e) => e.type === 'Opening')?.amount
  // 보관 해제하면 돌아갈 상태: 적금·예금은 출금 기록이 있으면 만기 수령·해지로 끝난 것이므로 완료로, 아니면 진행 중으로.
  // (적금·예금의 출금은 만기 수령·중도해지로만 생긴다. 금액 0원으로 판단하면 아직 입금 전인 새 적금도 완료가 돼 버린다)
  // some: 조건에 맞는 요소가 하나라도 있으면 true (C# LINQ의 Any)
  const isClosed = !isFree && entries.some((e) => e.type === 'Withdrawal')
  const unarchiveStatus: SavingStatus = isClosed ? 'Completed' : 'Active'

  return (
    <div className="flex flex-col gap-6">
      <BackLink />

      <div className="flex flex-col gap-1">
        <p className="text-sm text-muted-foreground">
          {SAVING_KIND_LABELS[saving.kind]}
          {saving.paymentType && ` · ${PAYMENT_TYPE_LABELS[saving.paymentType]}`}
          {saving.bankName && ` · ${saving.bankName}`}
          {!isActive && ` · ${STATUS_LABELS[saving.status]}`}
        </p>
        <h1 className="text-2xl font-bold">{saving.name}</h1>
      </div>

      {/* 상태에 따라 할 수 있는 일만 버튼으로 보여준다. flex-wrap: 모바일에서 넘치면 다음 줄로 */}
      <div className="flex flex-wrap gap-2">
        <Button variant="outline" size="sm" onClick={() => setIsEditOpen(true)}>
          수정
        </Button>
        {/* 자유저금은 목표를 채우면 "달성"으로 끝낸다. 적금·예금은 돈을 꺼내는 기록이 필요해서 만기 수령·중도해지로 끝낸다 */}
        {isActive && isFree && (
          <Button variant="outline" size="sm" disabled={isChangingStatus} onClick={() => changeStatus('Completed')}>
            달성 처리
          </Button>
        )}
        {isActive && !isFree && (
          <>
            <Button variant="outline" size="sm" onClick={() => setCloseType('Maturity')}>
              만기 수령
            </Button>
            <Button variant="outline" size="sm" onClick={() => setCloseType('Cancel')}>
              중도해지
            </Button>
          </>
        )}
        {saving.status === 'Completed' && isFree && (
          <Button variant="outline" size="sm" disabled={isChangingStatus} onClick={() => changeStatus('Active')}>
            다시 진행
          </Button>
        )}
        {/* 보관: 목록의 보관 탭으로 옮긴다. 기록은 그대로 남는다 (삭제와 다름) */}
        {saving.status === 'Archived' ? (
          <Button variant="outline" size="sm" disabled={isChangingStatus} onClick={() => changeStatus(unarchiveStatus)}>
            보관 해제
          </Button>
        ) : (
          <Button variant="outline" size="sm" disabled={isChangingStatus} onClick={() => changeStatus('Archived')}>
            보관
          </Button>
        )}
      </div>
      {actionError && (
        <p role="alert" className="text-sm text-destructive">
          {actionError}
        </p>
      )}

      <SavingSummaryCard saving={saving} />

      <Card className="gap-0 pb-0">
        <CardHeader className="border-b pb-4">
          <CardTitle>기록</CardTitle>
          <CardAction>
            {/* 진행 중인 저금에만 기록할 수 있다 (Backend도 막는다) */}
            <Button size="sm" onClick={openAddForm} disabled={!isActive}>
              <Plus />
              기록 추가
            </Button>
          </CardAction>
        </CardHeader>
        {entries.length === 0 ? (
          <p className="px-6 py-4 text-sm text-muted-foreground">아직 기록이 없습니다.</p>
        ) : (
          <ul className="divide-y">
            {entries.map((entry) => (
              <li key={entry.id}>
                {/* 기존 금액은 저금 수정에서만 바꾼다 → 누를 수 없는 줄.
                    진행 중이 아닌 저금(완료·보관)의 기록도 고치지 않는다 — 만기 수령·해지로 0원이 된 뒤 기록을 바꾸면 금액이 틀어진다 */}
                <EntryRow
                  entry={entry}
                  onClick={entry.type === 'Opening' || !isActive ? undefined : () => openEditForm(entry)}
                />
              </li>
            ))}
          </ul>
        )}
      </Card>

      <SavingEntryFormDialog
        open={isFormOpen}
        onOpenChange={setIsFormOpen}
        savingKind={saving.kind}
        entry={editingEntry}
        onSubmit={handleSubmit}
        onDelete={handleDelete}
      />

      <SavingFormDialog
        open={isEditOpen}
        onOpenChange={setIsEditOpen}
        saving={saving}
        openingAmount={openingAmount}
        onSubmit={handleUpdateSaving}
        onDelete={handleDeleteSaving}
      />

      <CloseSavingDialog closeType={closeType} onClose={() => setCloseType(null)} saving={saving} onSubmit={handleClose} />
    </div>
  )
}

function BackLink() {
  return (
    <Button variant="link" className="h-auto self-start p-0" asChild>
      <Link to="/savings">
        <ChevronLeft />
        저금 목록
      </Link>
    </Button>
  )
}

// 현재 금액 + 진행률 + 계산 결과 표. 값은 모두 Backend decimal 계산 결과 (표시만 한다)
function SavingSummaryCard({ saving }: { saving: Saving }) {
  const calc = saving.calculation
  const isFree = saving.kind === 'Free'
  // 진행률·계획 대비·예상 금액은 아직 모으는 중일 때만 의미가 있다.
  // 완료(만기 수령·해지 후 0원)나 보관된 저금에 "뒤처짐", "예상 수령"을 보여주면 헷갈려서 숨긴다
  const showPlan = saving.status === 'Active'

  return (
    <Card>
      <CardHeader>
        <CardDescription>현재 금액</CardDescription>
        <CardTitle className="text-3xl font-bold">
          <MoneyText amount={saving.balance} />
        </CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {showPlan && calc.amountProgress !== undefined && (
          <ProgressLine label="목표 달성" value={calc.amountProgress} />
        )}
        {showPlan && calc.timeProgress !== undefined && <ProgressLine label="기간 경과" value={calc.timeProgress} />}

        {/* dl/dt/dd: "이름 - 값" 목록을 뜻하는 HTML. 화면낭독기가 짝을 맞춰 읽는다 */}
        <dl className="grid grid-cols-2 gap-x-4 gap-y-3 text-sm sm:grid-cols-3">
          {showPlan && (
            <Item label="넣은 원금">
              <MoneyText amount={calc.paidPrincipal} />
            </Item>
          )}
          {isFree && saving.targetAmount !== undefined && (
            <Item label="목표 금액">
              <MoneyText amount={saving.targetAmount} />
            </Item>
          )}
          {showPlan && calc.monthlyRequired !== undefined && (
            <Item label="매달 필요한 금액">
              <MoneyText amount={calc.monthlyRequired} />
            </Item>
          )}
          {showPlan && calc.planDifference !== undefined && (
            <Item label="계획 대비">
              {/* 앞섬/뒤처짐을 글자로 쓰므로 부호 없이 크기만 보여준다 ("-300,000원 뒤처짐"처럼 겹치지 않게). Math.abs는 표시용 */}
              <MoneyText amount={Math.abs(calc.planDifference)} />
              <span className="text-muted-foreground"> {calc.planDifference >= 0 ? '앞섬' : '뒤처짐'}</span>
            </Item>
          )}
          {showPlan && calc.expectedPrincipal !== undefined && (
            <Item label="만기 예상 원금">
              <MoneyText amount={calc.expectedPrincipal} />
            </Item>
          )}
          {showPlan && calc.expectedInterest !== undefined && (
            <Item label="예상 이자 (세전)">
              <MoneyText amount={calc.expectedInterest} />
            </Item>
          )}
          {showPlan && calc.expectedTax !== undefined && (
            <Item label="예상 세금">
              <MoneyText amount={calc.expectedTax} />
            </Item>
          )}
          {showPlan && calc.expectedReceive !== undefined && (
            <Item label="예상 수령액 (세후)">
              <MoneyText amount={calc.expectedReceive} className="font-semibold" />
            </Item>
          )}
          <Item label={isFree ? '시작일' : '가입일'}>{formatFullDate(saving.startDate)}</Item>
          {saving.maturityDate && (
            <Item label={isFree ? '목표일' : '만기일'}>{formatFullDate(saving.maturityDate)}</Item>
          )}
          {saving.interestRate !== undefined && (
            <Item label="연이율">
              {saving.interestRate}% · {saving.interestMethod === 'Simple' ? '단리' : '월복리'} · 세율 {saving.taxRate}%
            </Item>
          )}
        </dl>
        {!showPlan && (
          <p className="text-xs text-muted-foreground">진행 중이 아니어서 진행률과 예상 금액은 보여주지 않습니다.</p>
        )}
        {showPlan && calc.expectedReceive !== undefined && (
          <p className="text-xs text-muted-foreground">
            예상 금액은 은행마다 계산 방식이 조금씩 달라 실제와 몇 원~몇십 원 다를 수 있습니다.
          </p>
        )}
        {saving.memo && <p className="text-sm text-muted-foreground">{saving.memo}</p>}
      </CardContent>
    </Card>
  )
}

function ProgressLine({ label, value }: { label: string; value: number }) {
  return (
    <div className="flex flex-col gap-1">
      <Progress value={Math.min(value, 100)} />
      <span className="text-xs text-muted-foreground">
        {label} {formatRatio(value)}
      </span>
    </div>
  )
}

function Item({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-0.5">
      <dt className="text-muted-foreground">{label}</dt>
      <dd>{children}</dd>
    </div>
  )
}

// 기록 한 줄. 출금은 빼는 돈이라 −, 나머지(기존 금액·입금·이자)는 +로 보여준다.
// 색은 수입/지출 색을 쓰지 않는다 — 입금·출금은 수입·지출이 아니다 (결정 D24)
function EntryRow({ entry, onClick }: { entry: SavingEntry; onClick?: () => void }) {
  const detail = [formatDate(entry.date), entry.memo, entry.transactionId !== undefined && '가계부 수입 연결']
    .filter(Boolean)
    .join(' · ')

  const content = (
    <>
      <div className="min-w-0">
        <p className="font-medium">{ENTRY_TYPE_LABELS[entry.type]}</p>
        <p className="truncate text-sm text-muted-foreground">{detail}</p>
      </div>
      {/* 표시용 부호만 바꾼다(-1 곱하기). 금액 계산이 아니라 MoneyText의 +/- 표시를 위한 것 */}
      <MoneyText
        amount={entry.type === 'Withdrawal' ? -entry.amount : entry.amount}
        signed
        className="shrink-0 font-semibold"
      />
    </>
  )
  const className = 'flex w-full items-center justify-between gap-4 px-6 py-3 text-left'

  return onClick ? (
    <button type="button" className={cn(className, 'hover:bg-muted/50')} onClick={onClick}>
      {content}
    </button>
  ) : (
    <div className={className}>{content}</div>
  )
}

export default SavingDetailPage
