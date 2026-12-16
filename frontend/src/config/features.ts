// 기능 스위치. 아직 만들지 않은 기능의 화면 코드는 지우지 않고, 여기서 꺼 두었다가 그 Phase에서 켠다.
// as const: 값을 고정(읽기 전용)으로 만든다. 다른 곳에서 실수로 바꿀 수 없다.
export const FEATURES = {
  // 거래에 계좌 연결·이체. Backend의 거래 API가 계좌를 받게 되면 true로 바꾼다. (Phase 8, 결정 D16)
  //   false일 때: 거래 입력 창의 계좌 선택·이체 버튼 숨김. 자산 화면(계좌 등록)은 이 스위치와 상관없이 쓸 수 있다
  accountLinks: false,
} as const
