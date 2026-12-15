# 디자인 시스템

Finora 화면 전체의 디자인 기준. 결정 D28, D29. 색상 값은 `frontend/src/index.css`에만 두고, 화면 코드는 테마 토큰(`bg-primary`, `text-muted-foreground` 등)만 쓴다.

## 만든 방법

[UI UX Pro Max](https://github.com/nextlevelbuilder/ui-ux-pro-max-skill) 스킬(`.claude/skills/ui-ux-pro-max`)로 추천을 받고, Finora에 맞지 않는 것은 바꿨다.

```bash
# 저장소 루트에서. Python 3 필요
python .claude/skills/ui-ux-pro-max/scripts/search.py "fintech banking personal finance app" --design-system -p Finora -f markdown
python .claude/skills/ui-ux-pro-max/scripts/search.py "fintech dashboard" --domain style
```

| 스킬 추천 | 채택 여부 |
|---|---|
| 스타일: Minimalism & Swiss Style (여백, 격자, 높은 대비) | 채택 — 기본 스타일 |
| 스타일: Bento Box Grid (크기가 다른 둥근 카드 격자) | 채택 — 대시보드·통계 카드 배치 |
| 스타일: Glassmorphism | 일부만 — 모바일 하단 탭처럼 "내용 위에 떠 있는 층"에만 흐림 효과 |
| 색: 신뢰의 파랑 + 수익의 초록 | primary는 파랑이 기본이며 포인트 색을 선택할 수 있다. 수입 초록은 유지한다 (D29) |
| 글꼴: IBM Plex Sans / Caveat 등 | 버림 — 한글이 없다. 기존 **Pretendard** 유지 |
| 다크 바탕을 기본으로 | 버림 — 기본은 시스템 설정을 따르며 라이트·다크를 직접 선택할 수 있다 (D29) |

화면 모드와 포인트 색은 브라우저별 localStorage에 저장한다. 기본값은 시스템 모드와 파랑이며, 시스템 모드에서 OS 변경을 즉시 반영한다. 금융 데이터나 계정 정보는 저장하지 않는다.

## 기준

- **바탕·카드**: 밝은 회색 바탕(`bg-background`) 위에 흰 카드(`bg-card`), 아주 옅은 그림자 + 테두리. 다크 모드는 남색 기운의 어두운 바탕, 카드는 조금 더 밝게.
- **포인트 색**: `primary`는 파랑(기본), 남색, 보라, 청록, 주황 중 선택한다. 장미(빨강 계열)는 지출 빨강과 헷갈려 뺐다. 버튼·선택된 메뉴·링크·포커스 테두리에 쓴다. 한 화면에 진하게 채운 주 버튼은 하나만.
- **테마 표면**: 선택한 포인트 색을 배경·사이드바·통계 카드 머리글에 옅게 반영한다. 차트의 데이터 색상과 수입·지출 의미 색상은 테마 색과 별개로 유지한다.
- **선택 상태**: 진하게 채우지 않고 `bg-primary/10 text-primary`(옅은 배경 + 선택한 포인트 색 글자).
- **모서리**: `--radius` 0.75rem. 카드 `rounded-xl`, 버튼·입력칸 `rounded-lg`.
- **금액**: 숫자 폭 고정(`tabular-nums`, 전체 적용). 수입/지출 색은 기존 `income`/`expense`, 차트 색은 기존 `chart-*` 그대로(색각 이상 검사를 거친 값이라 바꾸지 않는다).
- **접근성**: 글자 명암비 4.5:1 이상(라이트·다크 모두 계산으로 확인), 누르는 영역 44px 이상, 포커스 테두리 유지, "동작 줄이기" 설정이면 애니메이션 끔, 아이콘은 lucide(이모지 금지).
- **레이아웃**: 내용 최대 너비 `max-w-6xl`(1536px 이상 `max-w-7xl`), 모바일은 하단 탭(반투명 + 흐림), PC는 왼쪽 사이드 메뉴(흰색).
- **큰 화면 확대**: 1536px 이상은 `html` 글자 크기 112.5%, 1920px 이상은 125%. rem 기준이라 화면 전체가 비율대로 커진다.
- **금액 부호**: 수입·이자는 `+`, 지출·세금은 `-`를 붙인다. 색만으로 구분하지 않는다. 저금 입금·출금은 수입·지출이 아니므로 income/expense 색 대신 `chart-*` 색 아이콘을 쓴다 (D24).
- **대표 카드**: 화면마다 가장 중요한 숫자 하나만 포인트 색 바탕 카드(다크는 `bg-primary/20`)에 크게 둔다 — 대시보드 총자산, 저금 전체 합계, 저금 상세 현재 금액.
- **진행률**: 목표 대비 하나는 원형 게이지(`ProgressRing`), 기간 경과는 빗금 막대 + 오늘 표시(`PeriodTimeline`). 숫자를 글자로 함께 쓴다.
- **정보 타일**: 색 아이콘 배지(`chart-*`/의미 색) + 이름 + 큰 값. 가장 중요한 값 하나는 2칸 + 포인트 색 강조.
