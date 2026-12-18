// DecimalInput에 들어 있는 문자열을 API로 보낼 숫자로 바꾼다.
// 입력 중인 모양("0."만 친 상태, "." → DecimalInput이 "0."으로 보여 줌)은 아직 값을 고른 게 아니라서 빈 칸(undefined)으로 본다.
//   ''  → undefined (JSON에서 빠진다)
//   '0.' → undefined  — 그대로 Number('0.')을 하면 0이 되어, 현재가가 0원으로 저장되는 문제가 있었다
//   '0.5' → 0.5, '12.' → 12, '0' → 0
// (DecimalInput.tsx에 두지 않은 이유: 컴포넌트 파일에서 함수를 같이 내보내면 Vite 화면 새로고침(Fast Refresh)이 동작하지 않는다)
export function parseDecimalInput(text: string): number | undefined {
  if (text === '' || text === '.' || text === '0.') return undefined
  return Number(text)
}
