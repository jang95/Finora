import { useState, type ReactNode } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { CandlestickChart, ChevronRight, Landmark, PiggyBank, Plus, Wallet, type LucideIcon } from 'lucide-react'
import { Link } from 'react-router'
import AccountFormDialog from '@/components/asset/AccountFormDialog'
import AccountListCard from '@/components/asset/AccountListCard'
import MoneyText from '@/components/common/MoneyText'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { TONE_CLASSES, type Tone } from '@/lib/tones'
import { cn } from '@/lib/utils'
import {
  accountsQueryKey,
  addAccount,
  assetSummaryQueryKey,
  deleteAccount,
  getAccounts,
  getAssetSummary,
  updateAccount,
} from '@/services/assetService'
import { stocksQueryKey } from '@/services/stockService'
import { transactionsQueryKey } from '@/services/transactionService'
import type { Account, AccountInput } from '@/types/asset'

// 자산 화면 (결정 D30): 총자산 = 계좌 합계 + 저금 합계, 계좌 목록, 등록·수정 팝업
function AssetsPage() {
  const queryClient = useQueryClient()
  const accountsQuery = useQuery({ queryKey: accountsQueryKey, queryFn: getAccounts })
  const summaryQuery = useQuery({ queryKey: assetSummaryQueryKey, queryFn: getAssetSummary })

  const [isFormOpen, setIsFormOpen] = useState(false)
  // 수정 중인 계좌. null이면 새로 등록
  const [editingAccount, setEditingAccount] = useState<Account | null>(null)
  // 열 때마다 1씩 올려 폼을 새로 만든다 (TransactionsPage의 formKey 설명 참고)
  const [formKey, setFormKey] = useState(0)

  function openForm(account: Account | null) {
    setEditingAccount(account)
    setFormKey((key) => key + 1)
    setIsFormOpen(true)
  }

  // 저장·삭제가 끝나면 창을 닫고 ['accounts']로 시작하는 데이터(목록·합계)를 다시 불러온다.
  // 실패하면 service가 던진 ApiError가 폼까지 올라가 팝업 안에 문구로 보인다.
  async function closeAndRefresh() {
    setIsFormOpen(false)
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: accountsQueryKey }),
      // 거래 목록에 계좌 이름이 보이므로, 이름을 바꾸면 거래 데이터도 다시 불러와야 한다
      queryClient.invalidateQueries({ queryKey: transactionsQueryKey }),
      // 투자 화면의 종목 목록에도 증권 계좌 이름이 보인다
      queryClient.invalidateQueries({ queryKey: stocksQueryKey }),
    ])
  }

  async function handleSubmit(input: AccountInput) {
    if (editingAccount) await updateAccount(editingAccount.id, input)
    else await addAccount(input)
    await closeAndRefresh()
  }

  async function handleDelete() {
    if (editingAccount === null) return
    await deleteAccount(editingAccount.id)
    await closeAndRefresh()
  }

  const loadError = accountsQuery.error ?? summaryQuery.error
  if (loadError) {
    return (
      <p role="alert" className="text-destructive">
        {loadError.message}
      </p>
    )
  }

  const accounts = accountsQuery.data
  const summary = summaryQuery.data
  if (accounts === undefined || summary === undefined) {
    return <p className="text-muted-foreground">불러오는 중...</p>
  }

  const activeAccounts = accounts.filter((a) => a.isActive)
  const inactiveAccounts = accounts.filter((a) => !a.isActive)

  return (
    <div className="flex flex-col gap-6">
      <div className="flex items-center justify-between gap-4">
        <h1 className="text-2xl font-bold">자산</h1>
        <Button onClick={() => openForm(null)}>
          <Plus />
          계좌 등록
        </Button>
      </div>

      {/* 대표 카드: 저금·대시보드와 같은 모양 (DashboardPage 설명 참고) */}
      <Card className="bg-primary text-primary-foreground ring-0 dark:bg-primary/20 dark:text-foreground dark:ring-1 dark:ring-primary/30">
        <CardHeader>
          <CardDescription className="flex items-center gap-1.5 font-medium text-primary-foreground dark:text-foreground">
            <Wallet className="size-4" aria-hidden="true" />
            총자산
          </CardDescription>
          <CardTitle className="text-3xl font-bold tracking-tight [overflow-wrap:anywhere] sm:text-4xl">
            <MoneyText amount={summary.totalAssets} />
          </CardTitle>
        </CardHeader>
        <CardContent className="text-sm">계좌, 저금, 주식 평가금액을 더한 금액입니다.</CardContent>
      </Card>

      {/* 총자산이 무엇으로 이루어졌는지. 모바일은 위아래, sm 이상은 3칸 나란히.
          저금·주식 칸은 누르면 그 화면으로 간다 (모바일 하단 탭에 없는 투자 화면의 입구이기도 하다, 결정 D31) */}
      <div className="grid gap-4 sm:grid-cols-3">
        <Card>
          <AssetPart icon={Landmark} tone="blue" label="계좌" amount={summary.accountTotal} />
        </Card>
        <Link
          to="/savings"
          className="block rounded-xl focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none"
        >
          <Card className="transition-colors hover:bg-accent/40">
            <AssetPart icon={PiggyBank} tone="orange" label="저금" amount={summary.savingTotal}>
              <ChevronRight aria-hidden="true" className="size-5 shrink-0 text-muted-foreground" />
            </AssetPart>
          </Card>
        </Link>
        <Link
          to="/investments"
          className="block rounded-xl focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none"
        >
          <Card className="transition-colors hover:bg-accent/40">
            <AssetPart icon={CandlestickChart} tone="pink" label="주식" amount={summary.stockTotal}>
              <ChevronRight aria-hidden="true" className="size-5 shrink-0 text-muted-foreground" />
            </AssetPart>
          </Card>
        </Link>
      </div>

      {activeAccounts.length > 0 ? (
        <AccountListCard title="내 계좌" accounts={activeAccounts} onSelect={openForm} />
      ) : (
        <Card className="items-center gap-3 px-4 py-10 text-center text-sm text-muted-foreground">
          <Landmark className="size-8 text-muted-foreground/60" aria-hidden="true" />
          {inactiveAccounts.length > 0 ? '사용 중인 계좌가 없습니다.' : '등록된 계좌가 없습니다. 통장이나 현금을 등록해 보세요.'}
          <Button variant="outline" onClick={() => openForm(null)}>
            <Plus />
            계좌 등록
          </Button>
        </Card>
      )}

      {inactiveAccounts.length > 0 && (
        <AccountListCard title="사용 안 함" accounts={inactiveAccounts} onSelect={openForm} />
      )}

      <AccountFormDialog
        key={formKey}
        open={isFormOpen}
        onOpenChange={setIsFormOpen}
        account={editingAccount}
        onSubmit={handleSubmit}
        onDelete={handleDelete}
      />
    </div>
  )
}

interface AssetPartProps {
  icon: LucideIcon
  tone: Tone
  label: string
  amount: number
  // [children] 태그 사이에 넣은 내용이 들어오는 특별한 props. 여기서는 오른쪽 끝에 놓을 화살표 (없어도 된다)
  children?: ReactNode
}

// 총자산을 이루는 한 부분 (계좌 / 저금)
function AssetPart({ icon: Icon, tone, label, amount, children }: AssetPartProps) {
  return (
    <CardContent className="flex items-center gap-3">
      <span
        aria-hidden="true"
        className={cn('flex size-11 shrink-0 items-center justify-center rounded-xl', TONE_CLASSES[tone])}
      >
        <Icon className="size-5" />
      </span>
      <div className="flex min-w-0 flex-1 flex-col">
        <span className="text-sm font-medium text-muted-foreground">{label}</span>
        <MoneyText amount={amount} className="text-2xl font-bold tracking-tight [overflow-wrap:anywhere]" />
      </div>
      {children}
    </CardContent>
  )
}

export default AssetsPage
