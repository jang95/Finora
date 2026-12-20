// 기능 스위치. 아직 만들지 않은 기능의 화면 코드는 지우지 않고, 여기서 꺼 두었다가 그 Phase에서 켠다.
// as const: 값을 고정(읽기 전용)으로 만든다. 다른 곳에서 실수로 바꿀 수 없다.
export const FEATURES = {
  // 이체(내 계좌 간 이동). Phase 8에서 Backend가 이체를 받게 되어 켰다 (결정 D16, D34)
  //   false일 때: 거래 입력 창의 이체 버튼 숨김
  transfers: true,
} as const
