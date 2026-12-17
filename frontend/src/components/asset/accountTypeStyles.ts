import { Banknote, Landmark, Shapes, TrendingUp, type LucideIcon } from 'lucide-react'
import type { Tone } from '@/lib/tones'
import type { AccountType } from '@/types/asset'

// 계좌 종류별 아이콘과 배지 색. 목록에서 종류를 한눈에 구분한다. 색만으로 구분하지 않도록 종류 이름도 항상 함께 보여준다.
// (.ts 파일로 따로 둔 이유는 saving/kindIcons.ts 설명 참고)
export const ACCOUNT_TYPE_STYLES: Record<AccountType, { icon: LucideIcon; tone: Tone }> = {
  Bank: { icon: Landmark, tone: 'blue' },
  Cash: { icon: Banknote, tone: 'green' },
  Brokerage: { icon: TrendingUp, tone: 'pink' },
  Other: { icon: Shapes, tone: 'yellow' },
}
