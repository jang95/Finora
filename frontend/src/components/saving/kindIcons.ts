import { CalendarClock, House, Landmark, PiggyBank, type LucideIcon } from 'lucide-react'
import type { SavingKind } from '@/types/saving'

// 저금 종류별 아이콘: 자유저금 돼지저금통 / 적금 달력(매달 넣음) / 예금 은행 / 청약 집.
// 목록 카드(SavingCard)와 상세(SavingDetailPage)에서 같이 쓰려고 따로 뺐다.
// (.tsx 컴포넌트 파일에서 컴포넌트가 아닌 값을 export하면 개발 중 화면 갱신(Fast Refresh)이 깨질 수 있어 .ts 파일로 둔다)
// Record<SavingKind, ...>: 모든 종류를 빠짐없이 적어야 한다 (하나라도 빠지면 TypeScript 에러)
export const KIND_ICONS: Record<SavingKind, LucideIcon> = {
  Free: PiggyBank,
  Installment: CalendarClock,
  Deposit: Landmark,
  Housing: House,
}
