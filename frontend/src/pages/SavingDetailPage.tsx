import { useState, type ReactNode } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Archive,
  ArchiveRestore,
  ArrowDownToLine,
  ArrowUpFromLine,
  BadgeCheck,
  CalendarClock,
  CalendarDays,
  ChevronLeft,
  CircleX,
  Flag,
  HandCoins,
  Pencil,
  Percent,
  PiggyBank,
  Plus,
  Receipt,
  RotateCcw,
  Sparkles,
  StickyNote,
  Target,
  TrendingDown,
  TrendingUp,
  Trophy,
  Wallet,
  type LucideIcon,
} from 'lucide-react'
import { Link, useNavigate, useParams } from 'react-router'
import MoneyText from '@/components/common/MoneyText'
import CloseSavingDialog from '@/components/saving/CloseSavingDialog'
import { KIND_ICONS } from '@/components/saving/kindIcons'
import BalanceHistoryCard from '@/components/saving/BalanceHistoryCard'
import PeriodTimeline from '@/components/saving/PeriodTimeline'
import ProgressRing from '@/components/saving/ProgressRing'
import ProtectionNotice from '@/components/saving/ProtectionNotice'
import SavingEntryFormDialog from '@/components/saving/SavingEntryFormDialog'
import SavingFormDialog from '@/components/saving/SavingFormDialog'
import WeeklyPlanCard from '@/components/saving/WeeklyPlanCard'
import { Button } from '@/components/ui/button'
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { TONE_CLASSES, type Tone } from '@/lib/tones'
import { cn } from '@/lib/utils'
import { ApiError } from '@/services/api'
import { accountsQueryKey, getAccounts } from '@/services/assetService'
import {
  addSavingEntry,
  closeSaving,
  deleteSaving,
  deleteSavingEntry,
  getSavingDetail,
  getSavingsSummary,
  savingDetailQueryKey,
  savingsQueryKey,
  savingsSummaryQueryKey,
  updateSaving,
  updateSavingEntry,
  updateSavingStatus,
} from '@/services/savingService'
import { transactionsQueryKey } from '@/services/transactionService'
import {
  ENTRY_TYPE_LABELS,
  PAYMENT_TYPE_LABELS,
  SAVING_KIND_LABELS,
  TAX_TYPE_LABELS,
  type CloseSavingInput,
  type Saving,
  type SavingEntry,
  type SavingEntryInput,
  type SavingInput,
  type SavingStatus,
} from '@/types/saving'
import { formatDate, formatFullDate } from '@/utils/format'
import { daysBetween, getToday } from '@/utils/yearMonth'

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

  // 이 저금의 금융기관이 예금자보호 한도를 넘었는지. 저금 목록과 같은 queryKey라서 목록에서 들어오면 캐시를 바로 쓴다.
  // enabled: 금융기관 이름이 있고 돈이 남아 있는 저금일 때만 요청한다 (?.: 상세를 아직 못 불러왔으면 undefined)
  const today = getToday()
  const bankName = detailQuery.data?.saving.bankName
  const summaryQuery = useQuery({
    queryKey: savingsSummaryQueryKey(today, today),
    queryFn: () => getSavingsSummary(today, today),
    enabled: bankName !== undefined && detailQuery.data !== undefined && detailQuery.data.saving.balance > 0,
  })

  // 입금·출금에 연결할 계좌 목록 (결정 D35). 자산·가계부 화면과 같은 queryKey라 캐시를 같이 쓴다
  const accountsQuery = useQuery({ queryKey: accountsQueryKey, queryFn: getAccounts })

  // 기록이 바뀌면 이 상세뿐 아니라 목록·합계(['savings'] 아래 전부)도 낡은 데이터가 된다.
  // 이자 기록은 가계부 수입도 함께 만들거나 지우므로 ['transactions']도 invalidate한다 (가계부·대시보드·통계가 다시 불러옴)
  // 계좌에 연결한 입금·출금은 계좌 잔액·총자산을 바꾸므로 ['accounts']도 invalidate한다 (결정 D35)
  async function refresh() {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: savingsQueryKey }),
      queryClient.invalidateQueries({ queryKey: transactionsQueryKey }),
      queryClient.invalidateQueries({ queryKey: accountsQueryKey }),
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

  const { saving, entries, balanceHistory, weeklyPlan } = detailQuery.data
  const isActive = saving.status === 'Active'
  const isFree = saving.kind === 'Free'
  const isHousing = saving.kind === 'Housing'
  // 기존 금액(Opening) 기록. 저금 수정 폼의 "지금까지 넣은 금액" 칸을 채운다
  // find: 조건에 맞는 첫 번째 요소, 없으면 undefined (C# LINQ의 FirstOrDefault)
  const openingAmount = entries.find((e) => e.type === 'Opening')?.amount
  // 보관 해제하면 돌아갈 상태: 적금·예금은 출금 기록이 있으면 만기 수령·해지로 끝난 것이므로 완료로, 아니면 진행 중으로.
  // (적금·예금의 출금은 만기 수령·중도해지로만 생긴다. 금액 0원으로 판단하면 아직 입금 전인 새 적금도 완료가 돼 버린다)
  // some: 조건에 맞는 요소가 하나라도 있으면 true (C# LINQ의 Any)
  const isClosed = !isFree && entries.some((e) => e.type === 'Withdrawal')
  const unarchiveStatus: SavingStatus = isClosed ? 'Completed' : 'Active'

  const showPlan = isActive
  const calc = saving.calculation
  // 안내는 참고 정보라서 합계를 못 불러와도 화면을 막지 않고 안내만 빠진다
  // 청약은 예금자보호 대상이 아니라 같은 금융기관이어도 안내하지 않는다 (Backend 합계에서도 빠져 있다)
  const protectionWarnings =
    saving.balance > 0 && !isHousing ? (summaryQuery.data?.protectionWarnings.filter((w) => w.bankName === bankName) ?? []) : []
  // 기간 경과 막대는 진행 중이고, 기간 진행률과 끝나는 날짜가 모두 있을 때만
  const showTimeline = showPlan && calc.timeProgress !== undefined && saving.maturityDate !== undefined

  return (
    <div className="flex flex-col gap-6">
      <BackLink />

      <SavingHero saving={saving} showPlan={showPlan} />

      {/* 상태에 따라 할 수 있는 일만 버튼으로 보여준다. flex-wrap: 모바일에서 넘치면 다음 줄로 */}
      <div className="flex flex-wrap gap-2">
        <Button variant="outline" onClick={() => setIsEditOpen(true)}>
          <Pencil />
          수정
        </Button>
        {/* 자유저금은 목표를 채우면 "달성"으로 끝낸다. 적금·예금은 돈을 꺼내는 기록이 필요해서 만기 수령·중도해지로 끝낸다 */}
        {isActive && isFree && (
          <Button variant="outline" disabled={isChangingStatus} onClick={() => changeStatus('Completed')}>
            <Trophy />
            달성 처리
          </Button>
        )}
        {/* 청약은 만기가 없어서 "해지" 하나만 (결정 D33) */}
        {isActive && isHousing && (
          <Button variant="outline" onClick={() => setCloseType('Cancel')}>
            <CircleX />
            해지
          </Button>
        )}
        {isActive && !isFree && !isHousing && (
          <>
            <Button variant="outline" onClick={() => setCloseType('Maturity')}>
              <BadgeCheck />
              만기 수령
            </Button>
            <Button variant="outline" onClick={() => setCloseType('Cancel')}>
              <CircleX />
              중도해지
            </Button>
          </>
        )}
        {saving.status === 'Completed' && isFree && (
          <Button variant="outline" disabled={isChangingStatus} onClick={() => changeStatus('Active')}>
            <RotateCcw />
            다시 진행
          </Button>
        )}
        {/* 보관: 목록의 보관 탭으로 옮긴다. 기록은 그대로 남는다 (삭제와 다름) */}
        {saving.status === 'Archived' ? (
          <Button variant="outline" disabled={isChangingStatus} onClick={() => changeStatus(unarchiveStatus)}>
            <ArchiveRestore />
            보관 해제
          </Button>
        ) : (
          <Button variant="outline" disabled={isChangingStatus} onClick={() => changeStatus('Archived')}>
            <Archive />
            보관
          </Button>
        )}
      </div>
      {actionError && (
        <p role="alert" className="text-sm text-destructive">
          {actionError}
        </p>
      )}

      <ProtectionNotice warnings={protectionWarnings} />

      {/* PC(lg 이상): 왼쪽 요약 + 오른쪽 기록 2열. minmax(0,1fr): 긴 글자가 있어도 열이 넘치지 않게.
          items-start: 두 열의 높이를 억지로 맞추지 않는다 (기록이 짧으면 카드도 짧게) */}
      <div className="grid gap-6 lg:grid-cols-[minmax(0,1fr)_minmax(0,26rem)] lg:items-start">
        <div className="flex flex-col gap-6">
          {showTimeline && (
            <Card>
              <CardContent>
                <PeriodTimeline
                  value={calc.timeProgress!}
                  startDate={saving.startDate}
                  endDate={saving.maturityDate!}
                  startLabel={isFree ? '시작일' : '가입일'}
                  endLabel={isFree ? '목표일' : '만기일'}
                />
              </CardContent>
            </Card>
          )}

          <SavingStats saving={saving} showPlan={showPlan} showDates={!showTimeline} />

          {/* 26주형 적금이 아니면 Backend가 weeklyPlan을 보내지 않는다 */}
          {weeklyPlan && <WeeklyPlanCard weeks={weeklyPlan} />}

          {/* 기록이 하나도 없으면 그릴 것이 없다 */}
          {balanceHistory.length > 0 && (
            <BalanceHistoryCard
              history={balanceHistory}
              extendToToday={isActive}
              targetAmount={isActive ? saving.targetAmount : undefined}
            />
          )}
        </div>

        {/* lg:sticky lg:top-8: PC에서 화면을 내려도 기록 카드가 위에 붙어 따라온다 */}
        <Card className="gap-0 pb-0 lg:sticky lg:top-8">
          <CardHeader className="border-b pb-4">
            <CardTitle className="text-lg">기록</CardTitle>
            <CardDescription>{entries.length}건</CardDescription>
            <CardAction>
              {/* 진행 중인 저금에만 기록할 수 있다 (Backend도 409로 막는다). 완료·보관된 저금에서는 버튼을 숨긴다 */}
              {isActive && (
                <Button onClick={openAddForm}>
                  <Plus />
                  기록 추가
                </Button>
              )}
            </CardAction>
          </CardHeader>
          {entries.length === 0 ? (
            <p className="px-6 py-8 text-center text-sm text-muted-foreground">아직 기록이 없습니다.</p>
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
      </div>

      <SavingEntryFormDialog
        open={isFormOpen}
        onOpenChange={setIsFormOpen}
        savingKind={saving.kind}
        entry={editingEntry}
        accounts={accountsQuery.data ?? []}
        onSubmit={handleSubmit}
        onDelete={handleDelete}
      />

      <SavingFormDialog
        open={isEditOpen}
        onOpenChange={setIsEditOpen}
        saving={saving}
        openingAmount={openingAmount}
        hasLinkedAccount={entries.some((e) => e.accountId !== undefined)}
        onSubmit={handleUpdateSaving}
        onDelete={handleDeleteSaving}
      />

      <CloseSavingDialog
        closeType={closeType}
        onClose={() => setCloseType(null)}
        saving={saving}
        accounts={accountsQuery.data ?? []}
        onSubmit={handleClose}
      />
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

// 대표 카드: 종류·이름·현재 금액을 크게 + 오른쪽에 목표 달성 원형 게이지(또는 만기까지 D-day).
// 대시보드 총자산 카드와 같은 포인트 색 바탕이고, 뒤에 반투명 원을 겹쳐 깔아 밋밋하지 않게 한다
function SavingHero({ saving, showPlan }: { saving: Saving; showPlan: boolean }) {
  const calc = saving.calculation
  const isFree = saving.kind === 'Free'
  const KindIcon = KIND_ICONS[saving.kind]
  const showRing = showPlan && calc.amountProgress !== undefined
  // 게이지가 없을 때(예금, 자유적립 적금 등) 끝나는 날짜가 있으면 D-day를 대신 크게 보여준다
  const daysLeft = showPlan && !showRing && saving.maturityDate ? daysBetween(getToday(), saving.maturityDate) : null

  const tags = [
    SAVING_KIND_LABELS[saving.kind],
    saving.paymentType && PAYMENT_TYPE_LABELS[saving.paymentType],
    saving.bankName,
  ].filter(Boolean)

  return (
    <Card className="relative overflow-hidden bg-primary text-primary-foreground ring-0 dark:bg-primary/20 dark:text-foreground dark:ring-1 dark:ring-primary/30">
      {/* 장식용 원 두 개 (aria-hidden: 화면낭독기는 무시). pointer-events-none: 클릭을 막지 않게 */}
      <div aria-hidden="true" className="pointer-events-none absolute -top-20 -right-16 size-64 rounded-full bg-white/10 dark:bg-primary/15" />
      <div aria-hidden="true" className="pointer-events-none absolute -bottom-24 left-1/3 size-56 rounded-full bg-white/5 dark:bg-primary/10" />

      {/* relative: 장식 원(absolute)보다 글자가 위에 오게 한다 */}
      <CardContent className="relative flex flex-col gap-6 sm:flex-row sm:items-center sm:justify-between sm:py-2">
        <div className="flex min-w-0 flex-col gap-4">
          <div className="flex items-center gap-3">
            <span
              aria-hidden="true"
              className="flex size-12 shrink-0 items-center justify-center rounded-2xl bg-white/15 dark:bg-primary/20 dark:text-primary"
            >
              <KindIcon className="size-6" />
            </span>
            <div className="flex min-w-0 flex-col gap-1">
              <h1 className="truncate text-2xl font-bold sm:text-3xl">{saving.name}</h1>
              {/* 종류·납입 방식·은행을 알약 모양 꼬리표로. 진행 중이 아니면 상태도 붙인다 */}
              <div className="flex flex-wrap gap-1.5">
                {tags.map((tag) => (
                  <span key={tag} className="rounded-full bg-white/15 px-2.5 py-0.5 text-xs font-medium dark:bg-primary/15">
                    {tag}
                  </span>
                ))}
                {saving.status !== 'Active' && (
                  <span className="rounded-full bg-white px-2.5 py-0.5 text-xs font-semibold text-primary dark:bg-primary dark:text-primary-foreground">
                    {STATUS_LABELS[saving.status]}
                  </span>
                )}
              </div>
            </div>
          </div>

          <div className="flex flex-col gap-1">
            <span className="text-sm font-medium opacity-80">현재 금액</span>
            <MoneyText amount={saving.balance} className="text-4xl font-bold tracking-tight [overflow-wrap:anywhere] sm:text-5xl" />
          </div>
        </div>

        {showRing && <ProgressRing value={calc.amountProgress!} label="목표 달성" className="self-center dark:text-primary" />}
        {daysLeft !== null && (
          // D-day: 남은 날이 있으면 D-30, 당일 D-DAY, 지났으면 D+3
          <div className="flex shrink-0 flex-col items-center justify-center self-center rounded-2xl bg-white/15 px-8 py-5 dark:bg-primary/15">
            <span className="text-4xl font-bold tracking-tight tabular-nums sm:text-5xl dark:text-primary">
              {daysLeft > 0 ? `D-${daysLeft}` : daysLeft === 0 ? 'D-DAY' : `D+${-daysLeft}`}
            </span>
            {/* 날짜가 지났으면(D+) "까지" 대신 "지남" */}
            <span className="text-sm font-medium opacity-80">
              {isFree ? '목표일' : '만기'}
              {daysLeft >= 0 ? '까지' : ' 지남'}
            </span>
          </div>
        )}
      </CardContent>
    </Card>
  )
}

// 계산 결과 타일 묶음 (Bento 격자). 값은 모두 Backend decimal 계산 결과 (표시만 한다)
function SavingStats({ saving, showPlan, showDates }: { saving: Saving; showPlan: boolean; showDates: boolean }) {
  const calc = saving.calculation
  const isFree = saving.kind === 'Free'
  // 청약은 만기가 없어서 예상 값이 "오늘 해지하면" 기준이다 (결정 D33). 이름표만 바꾸고 값은 Backend 계산 그대로
  const isHousing = saving.kind === 'Housing'
  const expectedPrefix = isHousing ? '해지 시' : '예상'
  const diff = calc.planDifference

  return (
    <div className="flex flex-col gap-4">
      {/* 모바일 2열, sm 이상 3열. lg부터는 오른쪽에 기록 패널이 붙어 칸이 좁아지므로 다시 2열, 아주 넓은 화면(2xl)에서 3열.
          예상 수령액 타일만 2칸(col-span-2)을 차지해 눈에 띄게 한다 */}
      <dl className="grid grid-cols-2 gap-3 sm:grid-cols-3 sm:gap-4 lg:grid-cols-2 2xl:grid-cols-3">
        {showPlan && calc.expectedReceive !== undefined && (
          <StatTile icon={HandCoins} tone="primary" label={`${expectedPrefix} 수령액 (세후)`} highlight>
            <MoneyText amount={calc.expectedReceive} />
          </StatTile>
        )}
        {showPlan && (
          <StatTile icon={Wallet} tone="blue" label="넣은 원금">
            <MoneyText amount={calc.paidPrincipal} />
          </StatTile>
        )}
        {(isFree || isHousing) && saving.targetAmount !== undefined && (
          <StatTile icon={Target} tone="yellow" label="목표 금액">
            <MoneyText amount={saving.targetAmount} />
          </StatTile>
        )}
        {showPlan && calc.monthlyRequired !== undefined && (
          <StatTile icon={CalendarClock} tone="orange" label="매달 필요한 금액">
            <MoneyText amount={calc.monthlyRequired} />
          </StatTile>
        )}
        {showPlan && diff !== undefined && (
          // 계획보다 앞서면 초록(좋음)·위로 가는 화살표, 뒤처지면 빨강·아래 화살표. 글자(앞섬/뒤처짐)도 함께 쓴다
          <StatTile icon={diff >= 0 ? TrendingUp : TrendingDown} tone={diff >= 0 ? 'income' : 'expense'} label="계획 대비">
            {/* 앞섬/뒤처짐을 글자로 쓰므로 부호 없이 크기만 보여준다. Math.abs는 표시용 */}
            <span className={diff >= 0 ? 'text-income' : 'text-expense'}>
              <MoneyText amount={Math.abs(diff)} /> {diff >= 0 ? '앞섬' : '뒤처짐'}
            </span>
          </StatTile>
        )}
        {/* 청약은 만기 원금이 따로 없다 (넣은 원금과 같음) */}
        {showPlan && !isHousing && calc.expectedPrincipal !== undefined && (
          <StatTile icon={PiggyBank} tone="blue" label="만기 예상 원금">
            <MoneyText amount={calc.expectedPrincipal} />
          </StatTile>
        )}
        {showPlan && calc.expectedInterest !== undefined && (
          // 이자는 늘어나는 돈이라 초록 +, 세금은 빠지는 돈이라 빨강 - (부호로도 구분)
          <StatTile icon={Sparkles} tone="green" label={`${expectedPrefix} 이자 (세전)`}>
            <span className="text-income">
              +<MoneyText amount={calc.expectedInterest} />
            </span>
          </StatTile>
        )}
        {showPlan && calc.expectedTax !== undefined && (
          <StatTile icon={Receipt} tone="pink" label={`${expectedPrefix} 세금`}>
            <span className="text-expense">
              -<MoneyText amount={calc.expectedTax} />
            </span>
          </StatTile>
        )}
        {isHousing && calc.housingRate !== undefined && (
          <StatTile icon={Percent} tone="green" label="청약 금리">
            {calc.housingRate}%
            <span className="block text-xs font-medium text-muted-foreground">
              {saving.isYouthHousing ? '청년 주택드림' : '주택청약종합저축'} · {TAX_TYPE_LABELS[saving.taxType]} {saving.taxRate}%
            </span>
          </StatTile>
        )}
        {saving.interestRate !== undefined && (
          <StatTile icon={Percent} tone="green" label="연이율">
            {saving.interestRate}%
            <span className="block text-xs font-medium text-muted-foreground">
              {saving.interestMethod === 'Simple' ? '단리' : '월복리'} · {TAX_TYPE_LABELS[saving.taxType]} {saving.taxRate}%
            </span>
          </StatTile>
        )}
        {/* 기간 막대가 있으면 날짜는 막대 아래에 이미 있으므로 타일로는 보여주지 않는다 */}
        {showDates && (
          <StatTile icon={CalendarDays} tone="blue" label={isFree ? '시작일' : '가입일'}>
            {formatFullDate(saving.startDate)}
          </StatTile>
        )}
        {showDates && saving.maturityDate && (
          <StatTile icon={Flag} tone="orange" label={isFree ? '목표일' : '만기일'}>
            {formatFullDate(saving.maturityDate)}
          </StatTile>
        )}
      </dl>

      {!showPlan && (
        <p className="text-xs text-muted-foreground">진행 중이 아니어서 진행률과 예상 금액은 보여주지 않습니다.</p>
      )}
      {showPlan && calc.expectedReceive !== undefined && (
        <p className="text-xs text-muted-foreground">
          {isHousing
            ? '청약 이자는 해지할 때 한꺼번에 받습니다. 금리는 가입기간 구간 금리(정부 고시)이고, 금리가 바뀌면 변경일 이후만 새 금리가 붙어 실제와 다를 수 있습니다. 기존 금액은 일반 청약 금리로 계산합니다.'
            : '예상 금액은 은행마다 계산 방식이 조금씩 달라 실제와 몇 원~몇십 원 다를 수 있습니다.'}
        </p>
      )}
      {saving.memo && (
        <Card className="py-4">
          <CardContent className="flex gap-2 text-sm">
            <StickyNote className="size-4 shrink-0 text-muted-foreground" aria-hidden="true" />
            {saving.memo}
          </CardContent>
        </Card>
      )}
    </div>
  )
}

// 타일 하나: 색 아이콘 배지 + 이름 + 큰 값.
// highlight: 가장 중요한 숫자(예상 수령액) — 2칸 차지 + 포인트 색 테두리·배경 + 더 큰 글자
// dl 안의 div > dt + dd: "이름 - 값" 짝 (화면낭독기가 짝을 맞춰 읽는다)
function StatTile({
  icon: Icon,
  tone,
  label,
  highlight = false,
  children,
}: {
  icon: LucideIcon
  tone: Tone
  label: string
  highlight?: boolean
  children: ReactNode
}) {
  return (
    <div
      className={cn(
        'flex min-w-0 flex-col gap-3 rounded-xl border bg-card p-4 shadow-xs',
        highlight && 'col-span-2 border-primary/30 bg-primary/5',
      )}
    >
      <dt className="flex items-center gap-2 text-sm font-medium text-muted-foreground">
        <span aria-hidden="true" className={cn('flex size-8 shrink-0 items-center justify-center rounded-lg', TONE_CLASSES[tone])}>
          <Icon className="size-4" />
        </span>
        {label}
      </dt>
      <dd
        className={cn(
          'font-bold tracking-tight tabular-nums [overflow-wrap:anywhere]',
          highlight ? 'text-2xl text-primary sm:text-3xl' : 'text-lg sm:text-xl',
        )}
      >
        {children}
      </dd>
    </div>
  )
}

// 기록 종류별 아이콘·색. 입금·출금은 수입·지출이 아니라서 income/expense 색 대신 차트 팔레트 색을 쓴다 (결정 D24)
const ENTRY_STYLES: Record<SavingEntry['type'], { icon: LucideIcon; tone: Tone }> = {
  Opening: { icon: Wallet, tone: 'blue' },
  Deposit: { icon: ArrowDownToLine, tone: 'green' },
  Withdrawal: { icon: ArrowUpFromLine, tone: 'orange' },
  Interest: { icon: Sparkles, tone: 'yellow' },
}

// 기록 한 줄. 출금은 빼는 돈이라 −, 나머지(기존 금액·입금·이자)는 +로 보여준다.
function EntryRow({ entry, onClick }: { entry: SavingEntry; onClick?: () => void }) {
  // 올해 기록은 "10월 7일 (수)", 다른 해 기록은 연도까지 "2023년 1월 10일" ('YYYY-MM-DD' 앞 4글자가 연도)
  const dateText = entry.date.slice(0, 4) === getToday().slice(0, 4) ? formatDate(entry.date) : formatFullDate(entry.date)
  // 계좌를 연결한 입금·출금은 계좌 이름도 보여준다 (결정 D35)
  const detail = [dateText, entry.accountName, entry.memo, entry.transactionId !== undefined && '가계부 수입 연결']
    .filter(Boolean)
    .join(' · ')
  const { icon: Icon, tone } = ENTRY_STYLES[entry.type]

  const content = (
    <>
      <span aria-hidden="true" className={cn('flex size-10 shrink-0 items-center justify-center rounded-full', TONE_CLASSES[tone])}>
        <Icon className="size-5" />
      </span>
      <div className="min-w-0 flex-1">
        <p className="font-semibold">{ENTRY_TYPE_LABELS[entry.type]}</p>
        <p className="truncate text-sm text-muted-foreground">{detail}</p>
      </div>
      {/* 표시용 부호만 바꾼다(-1 곱하기). 금액 계산이 아니라 MoneyText의 +/- 표시를 위한 것 */}
      <MoneyText
        amount={entry.type === 'Withdrawal' ? -entry.amount : entry.amount}
        signed
        className="shrink-0 text-base font-bold"
      />
    </>
  )
  const className = 'flex w-full items-center gap-3 px-6 py-3.5 text-left'

  return onClick ? (
    <button type="button" className={cn(className, 'transition-colors hover:bg-primary/5')} onClick={onClick}>
      {content}
    </button>
  ) : (
    <div className={className}>{content}</div>
  )
}

export default SavingDetailPage
