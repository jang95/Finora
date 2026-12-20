import { useEffect, useState } from 'react'

// debounce: 값이 바뀐 뒤 delay(ms) 동안 더 바뀌지 않을 때만 새 값을 돌려준다.
// 종목 검색 칸에 "삼성전자"를 치면 글자마다(삼, 삼ㅅ, 삼성 ...) 서버를 부르지 않고, 손을 멈춘 뒤 한 번만 부른다.
// 타이머 방식은 StatisticsPage의 [debounce] 설명 참고 (값이 다시 바뀌면 cleanup이 이전 타이머를 지운다).
// 이름이 use로 시작하는 함수 = custom hook. 다른 hook(useState, useEffect)을 묶어 여러 화면에서 다시 쓴다
export function useDebouncedValue<T>(value: T, delay: number): T {
  const [debounced, setDebounced] = useState(value)
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(value), delay)
    return () => clearTimeout(timer)
  }, [value, delay])
  return debounced
}
