import { useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { PiggyBank, Plus } from 'lucide-react'
import MoneyText from '@/components/common/MoneyText'
import ProtectionNotice from '@/components/saving/ProtectionNotice'
import SavingCard from '@/components/saving/SavingCard'
import SavingFormDialog from '@/components/saving/SavingFormDialog'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'
import { accountsQueryKey } from '@/services/assetService'
import { addSaving, getSavings, getSavingsSummary, savingsQueryKey, savingsSummaryQueryKey } from '@/services/savingService'
import type { SavingInput, SavingStatus } from '@/types/saving'
import { getToday } from '@/utils/yearMonth'

// 탭 순서와 이름. 상태(status)별로 목록을 나눠 보여준다.
// as const: 배열을 "읽기 전용 + 값 그대로의 타입"으로 만든다 (value가 string이 아니라 'Active' 같은 리터럴 타입이 됨)
const STATUS_TABS = [
  { value: 'Active', label: '진행 중', empty: '진행 중인 저금이 없습니다.' },
  { value: 'Completed', label: '완료', empty: '달성하거나 만기 수령·해지한 저금이 없습니다.' },
  { value: 'Archived', label: '보관', empty: '보관한 저금이 없습니다.' },
  // satisfies: 값의 모양이 이 타입에 맞는지 검사만 하고, 타입은 as const로 만든 정확한 타입을 그대로 둔다.
  //   value에 'Done'처럼 SavingStatus에 없는 글자를 쓰면 여기서 에러가 난다.
] as const satisfies readonly { value: SavingStatus; label: string; empty: string }[]

// 저금 화면 (결정 D24): 전체 합계 + 상태별 목록 + 등록 팝업
function SavingsPage() {
  const today = getToday()
  const queryClient = useQueryClient()
  const [isFormOpen, setIsFormOpen] = useState(false)
  // 지금 보는 탭. 등록하면 "진행 중" 탭으로 돌려서 새 카드가 바로 보이게 하려고 state로 쥔다 (제어 컴포넌트)
  const [tab, setTab] = useState<SavingStatus>('Active')

  // [useQuery] 목록과 합계를 따로 불러온다. 두 key 모두 ['savings']로 시작하므로
  // 나중에 저금을 등록·수정하고 ['savings']를 invalidate하면 둘 다 다시 불러온다.
  const savingsQuery = useQuery({ queryKey: savingsQueryKey, queryFn: getSavings })
  // 전체 합계: 기간을 오늘 하루로 주면 totalBalance = 오늘까지의 모든 저금 금액 합계 (Backend decimal 계산)
  const summaryQuery = useQuery({
    queryKey: savingsSummaryQueryKey(today, today),
    queryFn: () => getSavingsSummary(today, today),
  })

  // 등록 성공 → ['savings']로 시작하는 데이터(목록·합계)를 낡은 것으로 표시(invalidate) → 화면에 보이는 것부터 다시 불러온다.
  // 실패하면 addSaving이 던진 ApiError가 폼까지 올라가서 팝업 안에 문구로 보인다 (팝업은 닫지 않는다)
  async function handleSubmit(input: SavingInput) {
    await addSaving(input)
    setIsFormOpen(false)
    setTab('Active') // 새 저금은 항상 진행 중
    await queryClient.invalidateQueries({ queryKey: savingsQueryKey })
    // 시작 금액이 있으면 총자산(대시보드 카드)과 자산 변화 그래프도 바뀐다 → ['accounts'] 아래도 다시 불러오게 한다 (결정 D36)
    await queryClient.invalidateQueries({ queryKey: accountsQueryKey })
  }

  const loadError = savingsQuery.error ?? summaryQuery.error
  if (loadError) {
    return (
      <p role="alert" className="text-destructive">
        {loadError.message}
      </p>
    )
  }

  const savings = savingsQuery.data
  const summary = summaryQuery.data
  if (savings === undefined || summary === undefined) {
    return <p className="text-muted-foreground">불러오는 중...</p>
  }

  return (
    <div className="flex flex-col gap-6">
      <div className="flex items-center justify-between gap-4">
        <h1 className="text-2xl font-bold">저금</h1>
        <Button onClick={() => setIsFormOpen(true)}>
          <Plus />
          저금 등록
        </Button>
      </div>

      {/* 대표 카드: 대시보드 총자산 카드와 같은 모양 (포인트 색 바탕, 다크 모드는 옅은 바탕. DashboardPage 설명 참고).
          화면에서 가장 중요한 숫자 하나만 진하게 강조한다 */}
      <Card className="bg-primary text-primary-foreground ring-0 dark:bg-primary/20 dark:text-foreground dark:ring-1 dark:ring-primary/30">
        <CardHeader>
          {/* 보관한 저금도 돈은 남아 있으므로 합계에 포함된다 */}
          <CardDescription className="flex items-center gap-1.5 font-medium text-primary-foreground dark:text-foreground">
            <PiggyBank className="size-4" aria-hidden="true" />
            전체 저금
          </CardDescription>
          <CardTitle className="text-3xl font-bold tracking-tight [overflow-wrap:anywhere] sm:text-4xl">
            <MoneyText amount={summary.totalBalance} />
          </CardTitle>
        </CardHeader>
        <CardContent className="text-sm">
          진행 중 {savings.filter((s) => s.status === 'Active').length}개
        </CardContent>
      </Card>

      {/* 예금자보호 한도를 넘은 금융기관이 없으면 빈 배열이라 아무것도 나오지 않는다 */}
      <ProtectionNotice warnings={summary.protectionWarnings} />

      {/* value/onValueChange: 탭 상태를 우리 state가 쥔다 (제어 컴포넌트, TransactionsPage 설명 참고).
          처음에는 defaultValue로 Tabs에 맡겼지만, 등록 후 탭을 코드로 바꿔야 해서 제어 방식으로 바꿨다.
          as: 탭 value는 STATUS_TABS에서만 나오므로 SavingStatus가 맞다 */}
      <Tabs value={tab} onValueChange={(value) => setTab(value as SavingStatus)} className="gap-4">
        <TabsList>
          {STATUS_TABS.map((tab) => (
            <TabsTrigger key={tab.value} value={tab.value}>
              {/* filter: 조건에 맞는 것만 남긴 새 배열 (C# LINQ의 Where). 개수만 세서 탭 이름 옆에 보여준다 */}
              {tab.label} {savings.filter((s) => s.status === tab.value).length}
            </TabsTrigger>
          ))}
        </TabsList>

        {STATUS_TABS.map((tab) => {
          const items = savings.filter((s) => s.status === tab.value)
          return (
            <TabsContent key={tab.value} value={tab.value}>
              {items.length === 0 ? (
                // 빈 화면: 카드 안에 아이콘 + 안내. 진행 중 탭이면 바로 등록할 수 있는 버튼도 둔다 (빈 화면에서 다음 행동을 알려주기)
                <Card className="items-center gap-3 py-10 text-center text-sm text-muted-foreground">
                  <PiggyBank className="size-8 text-muted-foreground/60" aria-hidden="true" />
                  {tab.empty}
                  {tab.value === 'Active' && (
                    <Button variant="outline" onClick={() => setIsFormOpen(true)}>
                      <Plus />
                      저금 등록
                    </Button>
                  )}
                </Card>
              ) : (
                // 모바일 1열 → md 2열 → xl 3열
                <ul className="grid grid-cols-1 gap-4 md:grid-cols-2 xl:grid-cols-3">
                  {items.map((saving) => (
                    <li key={saving.id}>
                      <SavingCard saving={saving} />
                    </li>
                  ))}
                </ul>
              )}
            </TabsContent>
          )
        })}
      </Tabs>

      <SavingFormDialog open={isFormOpen} onOpenChange={setIsFormOpen} onSubmit={handleSubmit} />
    </div>
  )
}

export default SavingsPage
