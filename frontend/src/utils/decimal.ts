// 쉼표를 넣어 보여주는 숫자 입력칸(DecimalInput, AmountInput)의 글자를 다루는 함수들.
// 값은 쉼표 없는 문자열('12500.5'), 화면에 보이는 글자는 쉼표가 있는 문자열('12,500.5')이다.
// (DecimalInput.tsx에 두지 않은 이유: 컴포넌트 파일에서 함수를 같이 내보내면 Vite 화면 새로고침(Fast Refresh)이 동작하지 않는다)

// DecimalInput에 들어 있는 문자열을 API로 보낼 숫자로 바꾼다.
// 입력 중인 모양("0."만 친 상태, "." → DecimalInput이 "0."으로 보여 줌)은 아직 값을 고른 게 아니라서 빈 칸(undefined)으로 본다.
//   ''  → undefined (JSON에서 빠진다)
//   '0.' → undefined  — 그대로 Number('0.')을 하면 0이 되어, 현재가가 0원으로 저장되는 문제가 있었다
//   '00.' → undefined — '100.'의 1을 지우고 바로 Enter를 친 상태. 앞의 0은 칸을 떠날 때 지우므로 여기서는 아직 남아 있을 수 있다
//   '0.5' → 0.5, '12.' → 12, '0' → 0
export function parseDecimalInput(text: string): number | undefined {
  const number = stripLeadingZeros(text)
  if (number === '' || number === '.' || number === '0.') return undefined
  return Number(number)
}

// 정수 부분에 3자리마다 쉼표. 정규식 \B(?=(\d{3})+(?!\d)): "뒤에 숫자가 3의 배수 개 남은 자리"를 찾는다
export function withCommas(value: string): string {
  const [whole, fraction] = value.split('.')
  const integer = whole.replace(/\B(?=(\d{3})+(?!\d))/g, ',')
  return fraction === undefined ? integer : `${integer}.${fraction}`
}

// 앞에 남은 0을 지운다. '007' → '7', '000' → '0'. 0 하나와 '0.5'는 그대로 둔다
// (?=\d): "뒤에 숫자가 더 있을 때만" 지운다는 조건 (앞을 보는 정규식, lookahead)
export function stripLeadingZeros(value: string): string {
  return value.replace(/^0+(?=\d)/, '')
}

// 사용자가 입력칸을 한 번 고친 직후의 상태
interface NumberEdit {
  raw: string // 브라우저가 고친 글자 그대로. 쉼표 자리가 아직 맞지 않다 ('12,500' 끝에 0을 치면 '12,5000')
  caret: number // 커서 위치 = 커서 왼쪽에 있는 글자 수
  previous: string // 고치기 전 값 (쉼표 없음)
  hadSelection: boolean // 고치기 전에 글자를 선택해 두었는지
  inputType: string // 무엇으로 고쳤는지. 브라우저가 알려준다 (InputEvent.inputType)
  maxDecimals: number // 소수 몇째 자리까지. 0이면 정수만
}

// 고친 글자를 정리해서 새 값, 화면에 보일 글자, 커서 자리를 돌려준다.
// 커서 왼쪽(left)과 오른쪽(right)을 끝까지 나눠 들고 있는 것이 핵심이다. 쉼표가 늘거나 줄면 커서의 "몇 번째 글자"는 달라지지만
// "왼쪽에 숫자가 몇 개 있는지"는 그대로라서, 그 숫자 바로 뒤로 커서를 돌려놓을 수 있다.
//   '1,2|50,000'에서 9를 치면 raw '1,29|50,000' → left '129', right '50000' → '12,950,000'에서 숫자 3개 뒤 → '12,9|50,000'
export function editNumberText({ raw, caret, previous, hadSelection, inputType, maxDecimals }: NumberEdit) {
  let left = keepNumber(raw.slice(0, caret), maxDecimals)
  let right = keepNumber(raw.slice(caret), maxDecimals)

  // 지우는 키를 눌렀는데 숫자가 그대로면 쉼표만 지워진 것이다. 쉼표는 다시 붙으므로 그 옆의 숫자를 대신 지운다.
  // 쉼표만 선택해서 지웠을 때는 그대로 둔다. 선택하지 않은 숫자까지 지우면 안 된다
  if (left + right === previous && !hadSelection) {
    if (inputType === 'deleteContentBackward') left = left.slice(0, -1) // Backspace
    if (inputType === 'deleteContentForward') right = right.slice(1) // Delete
  }

  // 앞의 0은 커서 왼쪽에 있는 것만 지운다. 오른쪽의 0은 아직 쓸모가 있다:
  // '1,050,000'의 1을 지우고 2를 치는 중에 0까지 지우면 '2,050,000'이 아니라 '250,000'이 된다 (남은 0은 칸을 떠날 때 지운다)
  const extraZeros = (left + right).length - stripLeadingZeros(left + right).length
  left = left.slice(extraZeros)
  // 점부터 치면 앞에 0을 붙인다 ('.5' → '0.5')
  if ((left + right).startsWith('.')) left = `0${left}`

  const value = limitDigits(left + right, maxDecimals)
  const text = withCommas(value)
  return { value, text, caret: caretAfter(text, limitDigits(left, maxDecimals).length) }
}

// 숫자와 점만 남긴다. 정규식 [^\d.]: 숫자(\d)도 점도 아닌 글자, g: 모두
function keepNumber(text: string, maxDecimals: number): string {
  const kept = text.replace(/[^\d.]/g, '')
  if (maxDecimals > 0) return kept
  // 정수만 받는 칸은 점 앞까지만 쓴다. '12500.00'에서 점만 지우면 100배인 '1250000'이 된다.
  // 점 뒤가 세 자리씩 두 번 이상이면 소수점이 아니라 쉼표처럼 자리를 나눈 점이다 ('1.234.567' → '1234567'). 이때는 점만 지운다
  const isGrouped = /^\d+(\.\d{3}){2,}$/.test(kept)
  return isGrouped ? kept.replaceAll('.', '') : kept.split('.')[0]
}

// 점은 첫 번째 것만 남기고 자릿수를 자른다. 소수 2자리 칸이면 '1.2.34' → '1.23'
// 정수 13자리: Backend 상한인 1조 원이 13자리다. 쉼표가 붙어 있어서 maxLength로는 자릿수를 셀 수 없다
function limitDigits(text: string, maxDecimals: number): string {
  // split('.'): 점을 기준으로 나눈다. 첫 조각이 정수, 나머지를 이어 붙인 것이 소수 (두 번째 점부터는 버린다)
  const [whole, ...fractions] = text.split('.')
  const integer = whole.slice(0, 13)
  if (fractions.length === 0) return integer
  return `${integer}.${fractions.join('').slice(0, maxDecimals)}`
}

// 쉼표를 빼고 센 count번째 글자의 바로 뒤 자리. ('12,600', 3) → 4 ('12,6' 뒤)
function caretAfter(text: string, count: number): number {
  let position = 0
  for (let passed = 0; passed < count; position++) {
    if (text[position] !== ',') passed++
  }
  return position
}
