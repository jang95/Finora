# 디자인 시스템

Finora 화면 전체의 디자인 기준. 결정 D28. 색상 값은 `frontend/src/index.css`에만 두고, 화면 코드는 테마 토큰(`bg-primary`, `text-muted-foreground` 등)만 쓴다.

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
| 색: 신뢰의 파랑 + 수익의 초록 | 채택 — primary 파랑, 수입 초록(기존 `income`) |
| 글꼴: IBM Plex Sans / Caveat 등 | 버림 — 한글이 없다. 기존 **Pretendard** 유지 |
| 다크 바탕을 기본으로 | 버림 — 기존처럼 OS 설정을 따른다 |

## 기준

- **바탕·카드**: 밝은 회색 바탕(`bg-background`) 위에 흰 카드(`bg-card`), 아주 옅은 그림자 + 테두리. 다크 모드는 남색 기운의 어두운 바탕, 카드는 조금 더 밝게.
- **포인트 색**: `primary`(파랑) 하나만. 버튼·선택된 메뉴·링크·포커스 테두리에 쓴다. 한 화면에 진하게 채운 주 버튼은 하나만.
- **선택 상태**: 진하게 채우지 않고 `bg-primary/10 text-primary`(옅은 배경 + 파란 글자).
- **모서리**: `--radius` 0.75rem. 카드 `rounded-xl`, 버튼·입력칸 `rounded-lg`.
- **금액**: 숫자 폭 고정(`tabular-nums`, 전체 적용). 수입/지출 색은 기존 `income`/`expense`, 차트 색은 기존 `chart-*` 그대로(색각 이상 검사를 거친 값이라 바꾸지 않는다).
- **접근성**: 글자 명암비 4.5:1 이상(라이트·다크 모두 계산으로 확인), 누르는 영역 44px 이상, 포커스 테두리 유지, "동작 줄이기" 설정이면 애니메이션 끔, 아이콘은 lucide(이모지 금지).
- **레이아웃**: 내용 최대 너비 `max-w-6xl`, 모바일은 하단 탭(반투명 + 흐림), PC는 왼쪽 사이드 메뉴(흰색).
