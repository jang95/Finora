import type { Stock } from '@/types/stock'
import { formatMonthDay } from '@/utils/format'

// 종목의 현재가(외화 종목은 지금 환율)가 "어디서 온 값인지" 짧은 문구 (결정 D37). 목록·상세에서 같은 문구를 쓴다
// - 원화 자동: "전일 종가 · 12월 18일 기준" / 외화 자동: "환율 12월 18일 기준"
// - 직접 입력: "직접 입력"
// - 현재가가 없으면 undefined (목록이 이미 "현재가 없음"을 보여준다)
// priceDate·exchangeRateDate는 Backend가 "자동 값을 실제로 썼을 때"만 보낸다 → 날짜가 없으면 직접 입력한 값이다
export function priceBasisLabel(stock: Stock): string | undefined {
  if (stock.currency === 'KRW') {
    if (stock.priceDate) return `전일 종가 · ${formatMonthDay(stock.priceDate)} 기준`
    return stock.currentPrice !== undefined ? '직접 입력' : undefined
  }
  if (stock.currentPrice === undefined) return undefined
  return stock.exchangeRateDate ? `현재가 직접 입력 · 환율 ${formatMonthDay(stock.exchangeRateDate)} 기준` : '직접 입력'
}
