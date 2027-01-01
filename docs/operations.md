# Finora 운영 안내 (집 미니 PC, 결정 D20 · D44)

운영 서버(미니 PC)에서 쓰는 명령어 모음. 모든 명령은 **저장소 루트**에서 실행한다.
실제 비밀번호·초대코드·Tailscale 주소·백업 파일은 이 문서에 적지 않는다. (Public 저장소)

## 배포

| 할 일 | 명령어 |
|---|---|
| 처음 배포 / 새 버전 배포 | `git pull` 후 `docker compose -f compose.prod.yaml build --pull`, 이어서 `docker compose -f compose.prod.yaml up -d` |
| 상태 보기 | `docker compose -f compose.prod.yaml ps` |
| 로그 보기 | `docker compose -f compose.prod.yaml logs -f api` |
| 초대코드 발급 | `docker compose -f compose.prod.yaml run --rm api invite create` (코드는 어디에도 기록하지 않는다) |

`--pull`: 바탕 이미지(.NET, Node)를 새로 받는다. 로그인(ASP.NET Core Identity) 코드는 NuGet이 아니라 .NET 이미지 안에 있어서, 이 옵션 없이 빌드하면 서버에 남은 예전 이미지를 다시 써서 **보안 패치가 들어가지 않는다**.

로컬 AI를 쓰는 서버에서는 `up -d`에 `--profile ai`를 붙인다 (아래 "로컬 AI"). 배포할 때는 `git pull`보다 먼저 `scripts/backup.sh`로 백업부터 만든다. 새 버전에 문제가 있으면 이 백업과 이전 코드로 되돌린다 (아래 "실제 복원").

배포하면 `migrate`가 DB 구조를 먼저 적용하고, 성공해야 `api`가 시작된다. 로그인 Cookie 키는 volume에 있어서 배포해도 로그아웃되지 않는다.

## 시세 API 인증키 (Phase 11, 결정 D37)

국내 종목 검색·전일 종가·환율 자동 갱신에 쓰는 인증키 두 개. **키 값은 이 문서·코드·커밋·채팅·사진 어디에도 남기지 않는다.**
키가 없어도 앱은 그대로 동작한다 (자동 갱신만 건너뛰고, 현재가·환율은 직접 입력).

### 발급

1. 공공데이터포털(data.go.kr) 로그인 → 아래 **두 서비스**를 각각 "활용신청" (개발계정, 자동 승인). 두 서비스는 같은 "일반 인증키"를 쓴다.
   - 금융위원회_주식시세정보 (`GetStockSecuritiesInfoService_V3`)
   - 금융위원회_증권상품시세정보 (`GetSecuritiesProductInfoService_V3`, ETF)
   - 마이페이지의 일반 인증키 중 **Decoding** 키를 쓴다. (Encoding 키를 넣어도 동작은 한다)
   - 승인 직후 1~2시간은 "등록되지 않은 키" 오류(HTTP 403)가 날 수 있다. 잠시 뒤 다시 확인한다.
2. 한국수출입은행 Open API(oapi.koreaexim.go.kr) → "현재환율" 인증키 발급.

### 개발 PC에 설정 (User Secrets, `backend/`에서)

```bash
dotnet user-secrets set "MarketData:DataGoKrServiceKey" "<공공데이터포털 키>" --project Finora.Api
dotnet user-secrets set "MarketData:KoreaEximAuthKey" "<수출입은행 키>" --project Finora.Api
dotnet run --project Finora.Api -- market refresh   # 지금 바로 받아서 저장 (결과 줄만 출력, 키는 출력하지 않는다)
```

### 운영 서버에 설정

1. 저장소 루트의 `.env`(Git에 올라가지 않음)에 두 줄을 채운다. 이름은 `.env.example`에 있다.
   ```bash
   nano .env    # MARKETDATA_DATAGOKR_SERVICE_KEY=…, MARKETDATA_KOREAEXIM_AUTH_KEY=…
   ```
2. `compose.prod.yaml`이 이 값을 환경 변수 `MarketData__DataGoKrServiceKey`, `MarketData__KoreaEximAuthKey`로 api 컨테이너에 넘긴다 (`__` = 설정의 `:`).
3. 다시 띄운다: `docker compose -f compose.prod.yaml up -d`
4. 바로 받기: `docker compose -f compose.prod.yaml run --rm api market refresh`

| 할 일 | 명령어 |
|---|---|
| 시세 지금 받기 | `docker compose -f compose.prod.yaml run --rm api market refresh` |
| 자동 갱신 로그 보기 | `docker compose -f compose.prod.yaml logs api \| grep 시세` |

자동 갱신: 서버 시작 1분 뒤 + 1시간마다 확인하고, 주식은 평일 14시 이후·환율은 평일 11시 30분 이후 새 값이 있어야 할 때만 외부를 부른다. 실패해도 1시간 뒤 다시 시도한다.

## 로컬 AI(Ollama) (Phase 12, 결정 D39)

통계 화면의 "AI 월간 분석"은 기본으로 집 서버의 **Ollama + Gemma 4 12B**가 만든다. 무료이고 데이터가 집 밖으로 나가지 않는다.
Claude API(아래 "AI 분석 API 키")는 설정으로 고를 수 있는 다른 선택지로 남아 있다.

- 분석 1회: CPU만으로 개발 PC 약 2분 46초, 미니 PC(N100) 약 10~12분 예상 (짧은 입력으로 잰 속도로 계산). 화면은 "만드는 중"을 보여 주고 끝나면 저절로 바뀐다 (뒤에서 생성).
- 메모리: 분석하는 동안 **약 8GB**를 더 쓴다. 분석은 서버 전체에서 **한 번에 하나씩** 처리한다 (다른 사람 요청은 줄을 선다).
- Ollama API에는 로그인이 없다. 포트를 밖으로 열지 않는다 (compose.prod.yaml의 ollama 서비스에는 `ports`가 없다).

### 개발 PC

1. Ollama 설치 (ollama.com에서 받기) → 실행하면 `http://localhost:11434`에서 기다린다.
2. 모델 받기 (수 GB): `ollama pull gemma4:12b`
3. 설정 없이 기본값으로 동작한다 (`Ai:Provider` = Ollama, `Ai:OllamaBaseUrl` = `http://localhost:11434`, `Ai:OllamaModel` = `gemma4:12b`).
   확인: 로그인 후 `GET /api/ai/status`의 `configured`가 `true`, `provider`가 `local`.

### 운영 서버 (compose.prod.yaml)

1. ollama 서비스까지 함께 띄운다: `docker compose -f compose.prod.yaml --profile ai up -d --build`
2. 처음 한 번 모델 받기 (volume `ollama-models`에 남는다):
   `docker compose -f compose.prod.yaml --profile ai exec ollama ollama pull gemma4:12b`
3. 설정은 `.env`에서 바꿀 수 있다 (비워 두면 기본값):

| `.env` | api 컨테이너 설정 | 기본값 |
|---|---|---|
| `AI_PROVIDER` | `Ai__Provider` | `Ollama` (`Anthropic`이면 Claude API) |
| `AI_OLLAMA_BASE_URL` | `Ai__OllamaBaseUrl` | `http://ollama:11434` (같은 compose 안의 ollama 서비스) |
| `AI_OLLAMA_MODEL` | `Ai__OllamaModel` | `gemma4:12b` |
| `AI_GENERATE_TIMEOUT_MINUTES` | `Ai__GenerateTimeoutMinutes` | `30` (분) |

| 할 일 | 명령어 |
|---|---|
| 받아 둔 모델 보기 | `docker compose -f compose.prod.yaml --profile ai exec ollama ollama list` |
| AI 분석 실패 로그 보기 | `docker compose -f compose.prod.yaml logs api \| grep -E "Ollama\|AI 분석"` |

- 화면에 "AI 서버에 연결할 수 없습니다"가 나오면: ollama 컨테이너가 꺼져 있거나(`--profile ai`를 빼고 띄움) 모델을 받지 않은 것이다.
  로그에 `ollama pull …`을 실행하라는 줄이 있으면 2번을 한다.
- 제한 시간(`Ai:GenerateTimeoutMinutes`, 운영 서버 30분 · 개발 PC 15분) 안에 끝나지 않으면 "AI 응답이 너무 오래 걸립니다"로 실패하고, Finora가 연결을 끊어 Ollama 계산도 멈춘다.
  읽던 묶음(`num_batch` 256토큰)까지는 마저 읽으므로 아주 느릴 때는 멈추기까지 조금 걸린다. 다른 무거운 프로그램이 같이 돌면 이 제한에 걸릴 수 있다.
- 서버를 다시 시작하면 만들던 분석은 "서버가 다시 시작되어 분석이 중단되었습니다"로 바뀐다. 다시 분석하면 된다.
- 로그에는 실패 종류·개수·토큰 수만 남고, 보낸 데이터·AI 답 내용은 남지 않는다.

## AI 분석 API 키 (Phase 12, 결정 D38)

`AI_PROVIDER=Anthropic`으로 Claude API를 고를 때만 필요하다. 통계 화면의 "AI 월간 분석"이 쓰는 Claude API 키 하나. **키 값은 이 문서·코드·커밋·채팅·사진 어디에도 남기지 않는다.**
키가 없어도 앱은 그대로 동작한다 (AI 분석 버튼만 보이지 않는다). 키가 있어도 각 사용자가 설정에서 동의해야 그 사람의 집계값을 보낸다.

### 발급

1. Claude Console(platform.claude.com) 로그인 → 결제 수단(크레딧) 등록 → **API Keys**에서 새 키 생성. 키는 만들 때 한 번만 보이므로 바로 아래 위치에 넣는다.
2. 비용 확인: 요청 1회 ≈ 입력 2~3천 + 출력 1~2천 토큰 (Opus 5.5 기준 0.05달러 미만). 사용자당 하루 10회로 제한한다. Console에서 월 사용 한도(Spend limit)를 낮게 걸어 두면 안전하다.

### 개발 PC에 설정 (User Secrets, `backend/`에서)

```bash
dotnet user-secrets set "Ai:Provider" "Anthropic" --project Finora.Api
dotnet user-secrets set "Ai:AnthropicApiKey" "<Claude API 키>" --project Finora.Api
```

설정 후 Backend를 다시 시작한다. 확인: 로그인 후 `GET /api/ai/status`의 `configured`가 `true`.

### 운영 서버에 설정

1. 저장소 루트의 `.env`에 `AI_PROVIDER=Anthropic`과 `AI_ANTHROPIC_API_KEY=…`를 채운다 (이름은 `.env.example`에 있다).
2. `compose.prod.yaml`이 이 값을 환경 변수 `Ai__AnthropicApiKey`로 api 컨테이너에 넘긴다.
3. 다시 띄운다: `docker compose -f compose.prod.yaml up -d`

| 할 일 | 명령어 |
|---|---|
| AI 호출 실패·거절 로그 보기 | `docker compose -f compose.prod.yaml logs api \| grep -E "Claude API\|AI 분석"` |

로그에는 실패 종류·거절 분류·토큰 수만 남고, 보낸 데이터·AI 답 내용·키는 남지 않는다.

## 백업

- `scripts/backup.sh`: DB를 `~/finora-backups`에 저장(14일치 보관)하고, `RCLONE_REMOTE`가 있으면 클라우드에 **암호화해서** 복사한다(30일치 보관).
- 매일 03:30에 systemd timer가 자동 실행한다 (설치: `docs/laptop-setup.md` 7장).

| 할 일 | 명령어 |
|---|---|
| 다음 실행 시각 | `systemctl --user list-timers finora-backup.timer` |
| 지금 바로 백업 | `systemctl --user start finora-backup.service` |
| 실행 기록 (실패 확인) | `journalctl --user -u finora-backup.service -n 20` |
| 클라우드 백업 목록 | `rclone ls finora-crypt:` |

- **한 달에 한 번** 복원 테스트를 한다. 클라우드에서 내려받은 파일로도 해 본다.
  ```bash
  scripts/restore-test.sh ~/finora-backups/finora-YYYYMMDD-HHMMSS.dump

  # 클라우드 파일로: 임시 폴더에 내려받아서 테스트
  mkdir -p ~/restore && rclone copy finora-crypt:finora-YYYYMMDD-HHMMSS.dump ~/restore/
  scripts/restore-test.sh ~/restore/finora-YYYYMMDD-HHMMSS.dump && rm -r ~/restore
  ```
  운영 DB는 건드리지 않고, 임시 DB에 복원해서 표별 행 수를 보여준 뒤 임시 DB를 지운다.

## 실제 복원 (배포 실패 · DB 손상 · 서버 고장 시)

운영 DB를 백업 시점으로 **되돌리는** 작업이다. 백업 이후 입력한 거래는 화면에서 사라진다.

**쓰던 DB는 지우지 않고 남겨 둔다.** 백업을 새 DB에 먼저 복원하고, 끝까지 성공했을 때만 쓰던 DB와 이름을 맞바꾼다. 그래서 중간에 실패하면 원래 데이터가 그대로 있고, 다 끝난 뒤에도 아래 "원래 데이터로 돌아가기"로 되돌릴 수 있다.

- 서버의 터미널에 아래 칸을 하나씩 순서대로 붙여넣는다. 연결이 끊기거나 새 터미널을 열었으면 1번부터 다시 한다. 여러 번 해도 괜찮다.
- 이 문서는 GitHub에서 본다. 4번에서 이전 코드로 바꾸면 서버에 있는 이 파일도 옛 내용이 된다.

### 1. 백업 파일 고르기

파일 이름이 백업한 날짜와 시각이다. 새 버전이 문제였으면 **배포 직전** 파일을 고른다.

```bash
cd ~/finora && ls -lh ~/finora-backups/
```

`YYYYMMDD-HHMMSS`를 고른 파일의 숫자로 바꿔서 붙여넣는다.

```bash
DUMP=~/finora-backups/finora-YYYYMMDD-HHMMSS.dump
```

서버에 쓸 파일이 없으면 클라우드에서 받는다 (목록 보기: `rclone ls finora-crypt:`).

```bash
mkdir -p ~/restore && rclone copy finora-crypt:finora-YYYYMMDD-HHMMSS.dump ~/restore/
DUMP=~/restore/finora-YYYYMMDD-HHMMSS.dump
```

서버가 고장 나 새로 만들 때는 먼저 `docs/laptop-setup.md` 순서대로 준비한다. (`.env` 값은 따로 안전한 곳에 보관해 둔다)

### 2. api 멈추기

지금부터 4번을 마칠 때까지 Finora에 접속할 수 없다.

```bash
docker compose -f compose.prod.yaml stop api &&
docker compose -f compose.prod.yaml up -d --wait db
```

마지막에 `Healthy`가 나오면 3번으로 간다. `unhealthy`가 나오면 DB가 켜지지 않은 것이다. 아직 아무것도 바뀌지 않았으니 `docker compose -f compose.prod.yaml logs db`로 원인부터 본다.

### 3. 복원하기

```bash
if [ -n "$(docker compose -f compose.prod.yaml ps -q api)" ]; then
  echo "멈춤: api가 켜져 있습니다. 2번부터 하세요."
else
  NOW=$(date +%Y%m%d_%H%M%S)
  # 빈 DB를 새로 만들어 거기에 복원한다. 쓰던 DB는 아직 건드리지 않는다
  docker compose -f compose.prod.yaml exec -T -e NOW="$NOW" db sh -ec '
    createdb -U "$POSTGRES_USER" -T template0 "${POSTGRES_DB}_new_$NOW"
    pg_restore -U "$POSTGRES_USER" -d "${POSTGRES_DB}_new_$NOW" --no-owner --exit-on-error
  ' < "$DUMP" &&
  # 여기까지 성공했을 때만 이름을 맞바꾼다. 둘 다 바뀌거나 둘 다 안 바뀐다
  docker compose -f compose.prod.yaml exec -T -e NOW="$NOW" db sh -ec '
    psql -U "$POSTGRES_USER" -d postgres -qc "
      ALTER DATABASE \"$POSTGRES_DB\" RENAME TO \"${POSTGRES_DB}_old_$NOW\";
      ALTER DATABASE \"${POSTGRES_DB}_new_$NOW\" RENAME TO \"$POSTGRES_DB\";"
    echo "복원 성공. 쓰던 DB는 이 이름으로 남겨 두었습니다: ${POSTGRES_DB}_old_$NOW"
  ' < /dev/null || echo "복원 실패. 쓰던 DB는 그대로입니다."
fi
```

`복원 성공`이 나오면 4번으로 간다. `복원 실패`가 나오면 바로 위의 오류를 본다.

- 파일이 없다고 나오면 파일 이름이 틀린 것이다. 1번부터 다시 한다.
- `pg_restore: error`가 나오면 파일이 깨진 것이다. 1번에서 다른 파일을 고른다.
- `being accessed by other users`나 `server closed the connection`이 나오면 백업 같은 다른 작업이 DB를 쓰고 있는 것이다. 1분 뒤 3번을 다시 한다.

복원을 그만두려면 `docker compose -f compose.prod.yaml up -d`를 실행한다. 쓰던 데이터 그대로 다시 켜진다.

### 4. 다시 띄우기

**새 버전이 문제였으면** 이전 코드로 띄운다. 지금 코드로 띄우면 문제가 된 새 버전이 다시 뜬다.

먼저 이 서버가 코드를 받은 기록을 본다.

```bash
git --no-pager log -g -10 --date=format:%Y%m%d-%H%M%S --format='%gd  %h  %s'
```

`{ }` 안이 받은 시각이고 백업 파일 이름과 같은 모양이다. 첫 줄은 지금 코드이니 빼고, 백업 파일보다 **먼저** 받은 줄 중 가장 위에 있는 것이 그때 쓰던 버전이다. 예를 들어 백업 파일이 `finora-20270110-090000.dump`이면 아래에서는 `bbbbbbb`다.

```
HEAD@{20270110-090512}  aaaaaaa  Merge pull request #9 ...
HEAD@{20270103-201130}  bbbbbbb  Merge pull request #8 ...
```

`xxxxxxx`를 고른 버전으로 바꿔서 붙여넣는다.

```bash
VERSION=xxxxxxx
```

```bash
git switch --detach "$VERSION" &&
docker compose -f compose.prod.yaml build --pull &&
docker compose -f compose.prod.yaml up -d &&
docker compose -f compose.prod.yaml logs migrate
```

- 마지막에 `DB가 이미 최신입니다.`가 나오면 정상이다. `Migration 적용: …`이 나오면 백업보다 새 코드를 고른 것이다. 2번부터 다시 하고, 여기서 한 줄 아래 버전을 고른다.
- 나중에 고친 버전을 배포할 때는 `git switch main`을 먼저 실행하고 평소처럼 배포한다.

**코드는 문제가 없었으면** (DB 손상, 서버 고장) 지금 코드 그대로 띄운다.

```bash
docker compose -f compose.prod.yaml up -d
```

켜져 있던 로컬 AI는 2번에서 멈추지 않으므로 여기서는 `--profile ai`를 붙이지 않아도 된다.

### 5. 확인하기

로그인해서 거래와 계좌 잔액이 백업 시점의 값인지 본다. 이상하면 바로 아래 방법으로 돌아간다.

새 서버에 로그인 키 volume(`finora-prod_dataprotection-keys`)을 옮기지 못했으면 가족 모두 한 번 다시 로그인해야 한다. (데이터는 그대로)

### 원래 데이터로 돌아가기

백업을 잘못 골랐거나 되돌리지 않는 편이 나았을 때, 남겨 둔 DB와 최신 코드로 돌아간다.

먼저 `cd ~/finora`로 옮긴 뒤 이름을 확인한다. `_old_` 뒤의 숫자가 복원한 시각이다. 이번에 여러 번 복원했으면 그중 **가장 이른 것**이 원래 데이터다. 이번에 생긴 것이 없으면 아직 아무것도 바뀌지 않은 것이다.

```bash
docker compose -f compose.prod.yaml exec -T db sh -c 'psql -U "$POSTGRES_USER" -d postgres -Atc "SELECT datname FROM pg_database ORDER BY datname"' < /dev/null
```

```bash
OLD=finora_old_YYYYMMDD_HHMMSS
```

api를 멈추고 이름을 바꾼다. 여기서도 아무 DB도 지우지 않는다. 복원했던 DB에는 `_old_` 이름이 새로 붙는다.

```bash
docker compose -f compose.prod.yaml stop api &&
docker compose -f compose.prod.yaml exec -T -e OLD="$OLD" -e NOW="$(date +%Y%m%d_%H%M%S)" db sh -ec '
  psql -U "$POSTGRES_USER" -d postgres -qc "
    ALTER DATABASE \"$POSTGRES_DB\" RENAME TO \"${POSTGRES_DB}_old_$NOW\";
    ALTER DATABASE \"$OLD\" RENAME TO \"$POSTGRES_DB\";"
  echo "원래 데이터로 바꿨습니다."
' < /dev/null
```

`원래 데이터로 바꿨습니다.`가 나오면 최신 코드로 띄운다. 오류가 나오면 아무것도 바뀌지 않은 것이니 `OLD=`의 이름을 확인하고 다시 한다.

```bash
git switch main &&
docker compose -f compose.prod.yaml build --pull &&
docker compose -f compose.prod.yaml up -d
```

### 남겨 둔 DB 지우기

며칠 써 보고 문제가 없으면 지운다. **지우면 원래 데이터로 돌아갈 수 없다.** 지금 쓰는 DB는 지우지 않는다.

```bash
docker compose -f compose.prod.yaml exec -T db sh -ec '
  for name in $(psql -U "$POSTGRES_USER" -d postgres -Atc "SELECT datname FROM pg_database"); do
    case "$name" in
      "$POSTGRES_DB"_old_* | "$POSTGRES_DB"_new_*) dropdb -U "$POSTGRES_USER" --echo "$name" ;;
    esac
  done
' < /dev/null
```

클라우드에서 받은 파일이 있으면 그것도 지운다: `rm -r ~/restore`

### 명령 설명 (급할 때는 건너뛴다)

- **쓰던 DB에 덮어쓰지 않는 이유**: `pg_restore --clean`은 백업 안에 있는 표만 지운다. 배포하면서 새로 생긴 표는 남고, 그 표가 가리키는 계좌와 카테고리도 지워지지 않아서 표마다 시점이 섞인다. 빈 DB에 복원하면 모든 표가 백업 시점이 된다.
- `up -d --wait db`: db만 켜고, 요청을 받을 준비가 될 때까지 기다린다.
- `sh -ec '…'`: 작은따옴표 안의 명령을 db 컨테이너 안에서 차례로 실행한다. `-e`: 하나라도 실패하면 거기서 멈춘다.
- `createdb -T template0`: 아무것도 더하지 않은 기본 틀로 빈 DB를 만든다.
- `&&`: 앞 명령이 성공했을 때만 다음 명령을 실행한다. 복원 도중에 Ctrl+C를 누르거나 연결이 끊겨도 이름은 바뀌지 않는다.
- `psql -c "…; …;"`: 한 번에 보낸 두 문장은 트랜잭션 하나로 묶인다. 이름이 하나만 바뀐 채로 멈추지 않는다.
- `exec -e NOW=…`: 서버에서 만든 값을 컨테이너 안으로 넘긴다.
- `< "$DUMP"`: 서버에 있는 파일을 컨테이너 안의 `pg_restore`로 보낸다. 파일이 없으면 명령이 아예 실행되지 않는다.
- `< /dev/null`: 입력을 비운다. 없으면 `exec`가 뒤에 함께 붙여넣은 줄을 입력으로 가져가서 그 줄이 실행되지 않는다.
- `git log -g`: 커밋 기록이 아니라 이 서버에서 코드가 바뀐 기록을 보여 준다.
- `git switch --detach`: 브랜치는 그대로 두고 그 시점의 코드만 꺼낸다.
