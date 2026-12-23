import { useQuery } from '@tanstack/react-query'
import { getMarketDataStatus, marketDataStatusQueryKey } from '@/services/marketDataService'

// 투자 화면 맨 아래: 시세 출처 표시 + 자동 갱신(주식 시세·환율)이 꺼져 있으면 안내 (결정 D37)
// 공공데이터(공공누리 1유형)는 출처를 밝히면 쓸 수 있다 → 항상 보여준다.
// 상태를 못 불러와도 화면 전체를 오류로 만들지 않는다 (부가 정보라서 조용히 안내만 뺀다)
function MarketDataFooter() {
  const statusQuery = useQuery({
    queryKey: marketDataStatusQueryKey,
    queryFn: getMarketDataStatus,
    // 서버가 하루 한 번 갱신하는 값이라 자주 다시 물을 필요가 없다
    staleTime: 10 * 60 * 1000,
  })
  const status = statusQuery.data

  return (
    <footer className="flex flex-col gap-1 text-xs text-muted-foreground">
      {/* 키가 없으면 검색·자동 시세가 비어 있는 이유를 알려준다. 경고가 아니라 안내라서 눈에 띄지 않게 같은 회색 글자 */}
      {/* 주식 시세(금융위원회)와 환율(한국수출입은행)은 인증키가 따로라서, 꺼진 쪽을 각각 알려준다 */}
      {status !== undefined && !status.stockPricesEnabled && <p>주식 시세 자동 갱신이 꺼져 있습니다 (인증키 미설정)</p>}
      {status !== undefined && !status.exchangeRatesEnabled && <p>환율 자동 갱신이 꺼져 있습니다 (인증키 미설정)</p>}
      <p>출처: 금융위원회(공공데이터포털), 한국수출입은행</p>
    </footer>
  )
}

export default MarketDataFooter
