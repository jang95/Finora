import { useQuery } from '@tanstack/react-query'
import MoneyText from '@/components/common/MoneyText'
import SavingCard from '@/components/saving/SavingCard'
import { Card, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'
import { getSavings, getSavingsSummary, savingsQueryKey, savingsSummaryQueryKey } from '@/services/savingService'
import type { SavingStatus } from '@/types/saving'
import { getToday } from '@/utils/yearMonth'

// 탭 순서와 이름. 상태(status)별로 목록을 나눠 보여준다.
// as const: 배열을 "읽기 전용 + 값 그대로의 타입"으로 만든다 (value가 string이 아니라 'Active' 같은 리터럴 타입이 됨)
const STATUS_TABS = [
  { value: 'Active', label: '진행 중', empty: '진행 중인 저금이 없습니다.' },
  { value: 'Completed', label: '달성', empty: '달성하거나 만기 수령·해지한 저금이 없습니다.' },
  { value: 'Archived', label: '보관', empty: '보관한 저금이 없습니다.' },
  // satisfies: 값의 모양이 이 타입에 맞는지 검사만 하고, 타입은 as const로 만든 정확한 타입을 그대로 둔다.
  //   value에 'Done'처럼 SavingStatus에 없는 글자를 쓰면 여기서 에러가 난다.
] as const satisfies readonly { value: SavingStatus; label: string; empty: string }[]

// 저금 화면 (결정 D24): 전체 합계 + 상태별 목록. 등록·수정 폼은 다음 단계에서 붙인다.
function SavingsPage() {
  const today = getToday()

  // [useQuery] 목록과 합계를 따로 불러온다. 두 key 모두 ['savings']로 시작하므로
  // 나중에 저금을 등록·수정하고 ['savings']를 invalidate하면 둘 다 다시 불러온다.
  const savingsQuery = useQuery({ queryKey: savingsQueryKey, queryFn: getSavings })
  // 전체 합계: 기간을 오늘 하루로 주면 totalBalance = 오늘까지의 모든 저금 금액 합계 (Backend decimal 계산)
  const summaryQuery = useQuery({
    queryKey: savingsSummaryQueryKey(today, today),
    queryFn: () => getSavingsSummary(today, today),
  })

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
      <h1 className="text-2xl font-bold">저금</h1>

      <Card>
        <CardHeader>
          {/* 보관한 저금도 돈은 남아 있으므로 합계에 포함된다 */}
          <CardDescription>전체 저금</CardDescription>
          <CardTitle className="text-2xl font-bold">
            <MoneyText amount={summary.totalBalance} />
          </CardTitle>
        </CardHeader>
      </Card>

      {/* defaultValue: 처음 열릴 탭만 정하고, 이후 탭 전환은 Tabs가 알아서 기억한다 (비제어 컴포넌트).
          가계부 화면은 탭에 따라 불러올 데이터가 달라서 value/onValueChange로 직접 쥐었지만(제어),
          여기는 이미 불러온 목록을 나눠 보여주기만 해서 Tabs에 맡긴다. */}
      <Tabs defaultValue="Active" className="gap-4">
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
                <p className="py-6 text-center text-sm text-muted-foreground">{tab.empty}</p>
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
    </div>
  )
}

export default SavingsPage
