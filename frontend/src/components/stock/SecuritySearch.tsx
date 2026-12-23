import { useId, useState, type KeyboardEvent } from 'react'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Search } from 'lucide-react'
import { Input } from '@/components/ui/input'
import { cn } from '@/lib/utils'
import { useDebouncedValue } from '@/hooks/useDebouncedValue'
import { searchSecurities, securitiesQueryKey } from '@/services/marketDataService'
import type { Security } from '@/types/marketData'
import { formatMonthDay, formatPrice } from '@/utils/format'

// 검색어가 이만큼 되어야 서버를 부른다 (Backend MarketDataService.MinQueryLength와 같다)
const MIN_QUERY_LENGTH = 2
// 입력을 멈추고 이만큼(ms) 지나야 검색한다
const DEBOUNCE_MS = 300

const MARKET_LABELS: Record<Security['market'], string> = {
  KOSPI: '코스피',
  KOSDAQ: '코스닥',
  KONEX: '코넥스',
  ETF: 'ETF',
}

interface SecuritySearchProps {
  onSelect: (security: Security) => void
}

// 국내 종목 검색칸 (결정 D37). 고르면 부모(StockForm)가 이름·종목코드·통화(KRW)를 채우고 자동 시세를 켠다.
//
// [combobox] "입력칸 + 고를 수 있는 목록"을 묶은 UI. 화면낭독기가 알아듣도록 WAI-ARIA 규칙대로 속성을 붙인다
// - 입력칸: role="combobox", aria-expanded(목록이 열렸는지), aria-controls(어느 목록을 다루는지 = 목록의 id)
// - 목록: role="listbox", 각 줄: role="option" + aria-selected(키보드로 가리키는 줄인지)
// - aria-activedescendant: 포커스는 입력칸에 그대로 두고 "지금 가리키는 줄"의 id만 알려준다.
//   그래서 ↑↓로 줄을 옮기면서도 계속 글자를 칠 수 있다 (포커스를 줄로 옮기면 입력이 끊긴다)
// shadcn의 Command(cmdk)는 받아 온 목록을 화면에서 다시 거르는 용도라, 서버 검색에는 이렇게 직접 만드는 편이 단순하다
function SecuritySearch({ onSelect }: SecuritySearchProps) {
  const [query, setQuery] = useState('')
  const [isOpen, setIsOpen] = useState(false)
  // 키보드로 가리키는 줄 번호. -1이면 아무 줄도 가리키지 않음
  const [activeIndex, setActiveIndex] = useState(-1)
  // useId: 화면마다 겹치지 않는 id를 만든다 (aria-controls·aria-activedescendant가 이 id로 서로를 가리킨다)
  const listId = useId()
  const optionId = (index: number) => `${listId}-option-${index}`

  const trimmed = query.trim()
  // 300ms 동안 입력이 멈춘 검색어 (useDebouncedValue 설명 참고)
  const debouncedQuery = useDebouncedValue(trimmed, DEBOUNCE_MS)
  const canSearch = debouncedQuery.length >= MIN_QUERY_LENGTH

  const searchQuery = useQuery({
    queryKey: securitiesQueryKey(debouncedQuery),
    queryFn: () => searchSecurities(debouncedQuery),
    enabled: canSearch,
    // keepPreviousData: 새 검색어 결과를 기다리는 동안 이전 결과를 그대로 보여준다 (목록이 깜빡이며 비지 않게)
    placeholderData: keepPreviousData,
    // 종가는 하루 한 번 바뀐다 → 5분 동안은 같은 검색어를 다시 부르지 않는다
    staleTime: 5 * 60 * 1000,
  })

  const results = canSearch ? (searchQuery.data ?? []) : []
  // 아직 입력 중(debounce 대기)이거나 서버 응답을 기다리는 중
  const isWaiting = trimmed !== debouncedQuery || searchQuery.isFetching
  // 지금 보이는 목록이 "이전 검색어의 결과"인지. isPlaceholderData: keepPreviousData로 빌려 온 이전 결과를 보여주는 중.
  // 이때는 목록을 흐리게 하고 고르지 못하게 한다 ("삼성"을 지우고 "카카오"를 빨리 친 뒤 Enter → 삼성전자가 골라지는 실수 방지)
  const isStale = isWaiting || searchQuery.isPlaceholderData
  const showList = isOpen && trimmed.length >= MIN_QUERY_LENGTH
  // 결과 목록(listbox)이 실제로 화면에 있을 때만 aria-controls로 가리킨다 (없는 id를 가리키면 화면낭독기가 헷갈린다)
  const hasListbox = showList && !searchQuery.isError && results.length > 0

  function select(security: Security) {
    onSelect(security)
    setQuery('')
    setIsOpen(false)
    setActiveIndex(-1)
  }

  // 가리키는 줄을 바꾸고, 목록이 길어 안 보이는 줄이면 보이게 스크롤한다
  function moveTo(index: number) {
    setActiveIndex(index)
    document.getElementById(optionId(index))?.scrollIntoView({ block: 'nearest' })
  }

  function handleKeyDown(event: KeyboardEvent<HTMLInputElement>) {
    // isComposing: 한글을 조합하는 중("카카ㅇ")에 누른 Enter는 글자 확정용이다. 이때는 고르기·저장으로 처리하지 않는다
    if (event.key === 'Enter' && event.nativeEvent.isComposing) return
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      // preventDefault: 입력칸 커서가 맨 앞·뒤로 튀는 기본 동작을 막는다
      event.preventDefault()
      setIsOpen(true)
      // 새 결과가 오기 전(isStale)에는 이전 결과 줄로 옮겨 가지 않는다
      if (results.length === 0 || isStale) return
      // 끝에서 한 번 더 누르면 반대쪽 끝으로 돈다 (% 나머지 연산)
      const step = event.key === 'ArrowDown' ? 1 : -1
      const start = activeIndex === -1 && step === -1 ? 0 : activeIndex
      moveTo((start + step + results.length) % results.length)
    } else if (event.key === 'Enter') {
      // 목록이 열려 있으면 Enter는 "이 종목 고르기". 폼 제출(저장)로 넘어가지 않게 막는다
      if (showList && !isStale && activeIndex >= 0 && activeIndex < results.length) {
        event.preventDefault()
        select(results[activeIndex])
      } else if (showList) {
        event.preventDefault()
      }
    } else if (event.key === 'Escape' && showList) {
      // 목록만 닫는다. 팝업까지 닫히지 않게 하는 처리는 StockFormDialog의 onEscapeKeyDown 참고
      setIsOpen(false)
      setActiveIndex(-1)
    }
  }

  return (
    // relative: 아래 결과 목록(absolute)이 이 상자를 기준으로 자리를 잡는다
    <div className="relative">
      <div className="relative">
        <Search aria-hidden="true" className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted-foreground" />
        <Input
          id="securitySearch"
          role="combobox"
          // aria-autocomplete="list": 입력하면 고를 목록을 보여준다는 뜻
          aria-autocomplete="list"
          aria-expanded={showList}
          aria-controls={hasListbox ? listId : undefined}
          aria-activedescendant={hasListbox && !isStale && activeIndex >= 0 ? optionId(activeIndex) : undefined}
          autoComplete="off"
          // enterKeyHint: 휴대폰 키보드의 Enter 자리에 "검색"을 보여준다
          enterKeyHint="search"
          className="pl-8"
          placeholder="종목 이름이나 코드 (예: 삼성, 005930)"
          value={query}
          onChange={(event) => {
            setQuery(event.target.value)
            setIsOpen(true)
            setActiveIndex(-1)
          }}
          onFocus={() => setIsOpen(true)}
          // 다른 곳을 누르면 닫는다. 목록 줄은 onMouseDown에서 포커스 이동을 막아서, 줄을 눌러도 먼저 닫히지 않는다
          onBlur={() => setIsOpen(false)}
          onKeyDown={handleKeyDown}
        />
      </div>

      {/* aria-live="polite": 내용이 바뀌면 화면낭독기가 하던 말을 마친 뒤 읽어 준다 (결과 개수 안내) */}
      <p aria-live="polite" className="sr-only">
        {showList && !isStale ? `검색 결과 ${results.length}개` : ''}
      </p>

      {showList && (
        // 떠 있는 목록: absolute top-full = 입력칸 바로 아래에 겹쳐 띄운다. 자리를 차지하지 않아서
        // 목록이 열리고 닫혀도 팝업 높이가 그대로다 → 가운데 정렬된 팝업이 위아래로 움직여 잘못 누르는 일이 없다.
        // z-10: 아래 입력칸들 위에 보이게. 높이는 화면 높이의 40%(최대 16rem)까지, 넘치면 목록 안에서 스크롤
        <div className="absolute top-full right-0 left-0 z-10 mt-1 overflow-hidden rounded-lg border bg-popover text-popover-foreground shadow-md">
          {searchQuery.isError ? (
            <p role="alert" className="px-3 py-3 text-sm text-destructive">
              {searchQuery.error.message}
            </p>
          ) : results.length === 0 ? (
            <p className="px-3 py-3 text-sm text-muted-foreground">
              {isWaiting
                ? '검색 중...'
                : `"${trimmed}"에 맞는 국내 종목이 없습니다. 해외 종목은 아래에 이름과 통화를 직접 입력하세요.`}
            </p>
          ) : (
            <ul
              id={listId}
              role="listbox"
              aria-label="종목 검색 결과"
              // aria-busy: "목록을 새로 받는 중"이라고 화면낭독기에 알린다. 그동안은 흐리게(opacity-50) 보여주고 고를 수 없다
              aria-busy={isStale}
              className={cn('max-h-[min(16rem,40svh)] overflow-y-auto py-1 transition-opacity', isStale && 'opacity-50')}
            >
              {results.map((security, index) => (
                <li
                  key={security.code}
                  id={optionId(index)}
                  role="option"
                  aria-selected={!isStale && index === activeIndex}
                  aria-disabled={isStale}
                  // 마우스 버튼을 누르는 순간 입력칸이 포커스를 잃지(blur → 목록 닫힘) 않게 막는다
                  onMouseDown={(event) => event.preventDefault()}
                  onClick={() => {
                    if (!isStale) select(security)
                  }}
                  onMouseMove={() => {
                    if (!isStale) setActiveIndex(index)
                  }}
                  className={cn(
                    'flex min-h-11 items-center justify-between gap-3 px-3 py-2 text-sm',
                    isStale ? 'cursor-wait' : 'cursor-pointer',
                    !isStale && index === activeIndex && 'bg-accent text-accent-foreground',
                  )}
                >
                  <span className="flex min-w-0 flex-col">
                    <span className="truncate font-medium">{security.name}</span>
                    <span className="text-xs text-muted-foreground tabular-nums">
                      {security.code} · {MARKET_LABELS[security.market]}
                    </span>
                  </span>
                  <span className="flex shrink-0 flex-col items-end">
                    <span className="font-medium tabular-nums">{formatPrice(security.closePrice, 'KRW')}</span>
                    <span className="text-xs text-muted-foreground">{formatMonthDay(security.priceDate)} 종가</span>
                  </span>
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </div>
  )
}

export default SecuritySearch
