import { useEffect, useState } from 'react'
import { Monitor, Moon, Palette, Sun, type LucideIcon } from 'lucide-react'
import SettingsCard from '@/components/settings/SettingsCard'

// 화면 설정 카드 (결정 D29): 화면 모드와 포인트 색을 고른다.
// 실제 적용(<html class="dark" data-accent="...">)은 index.html의 스크립트가 맡고, 이 카드는 선택만 받는다.
// 서버가 아니라 브라우저 localStorage에 저장하므로 기기(브라우저)마다 따로 정한다.

// 'system' | 'light' | 'dark': 이 세 문자열만 들어갈 수 있는 타입 (C#의 enum과 비슷한 역할)
type Mode = 'system' | 'light' | 'dark'
type Accent = 'blue' | 'navy' | 'violet' | 'teal' | 'orange'
type Appearance = { mode: Mode; accent: Accent }

const STORAGE_KEY = 'finora-appearance'

const modes: { value: Mode; label: string; icon: LucideIcon }[] = [
  { value: 'system', label: '시스템', icon: Monitor },
  { value: 'light', label: '라이트', icon: Sun },
  { value: 'dark', label: '다크', icon: Moon },
]
const accents: { value: Accent; label: string }[] = [
  { value: 'blue', label: '파랑' },
  { value: 'navy', label: '남색' },
  { value: 'violet', label: '보라' },
  { value: 'teal', label: '청록' },
  { value: 'orange', label: '주황' },
]

// 저장된 값을 읽는다. 값이 없거나, 깨졌거나, 모르는 값이면 기본값(시스템·파랑)을 쓴다
function readAppearance(): Appearance {
  try {
    const saved = JSON.parse(localStorage.getItem(STORAGE_KEY) || '{}')
    return {
      mode: modes.some((item) => item.value === saved.mode) ? saved.mode : 'system',
      accent: accents.some((item) => item.value === saved.accent) ? saved.accent : 'blue',
    }
  } catch {
    return { mode: 'system', accent: 'blue' }
  }
}

export default function AppearanceCard() {
  // useState(readAppearance): 함수 자체를 넘기면 첫 렌더 때 한 번만 실행해 초기값을 만든다
  //   (readAppearance()처럼 호출해서 넘기면 렌더할 때마다 localStorage를 다시 읽는다)
  const [appearance, setAppearance] = useState(readAppearance)
  const [storageError, setStorageError] = useState(false)

  // 다른 탭에서 설정을 바꾸면 index.html 스크립트가 'finora-appearance-sync' 이벤트를 보낸다.
  // 그 값으로 이 카드의 선택 표시도 맞춘다.
  // useEffect의 return 함수: 카드가 화면에서 사라질 때 실행된다. 등록한 이벤트를 해제해 중복 등록을 막는다
  useEffect(() => {
    const sync = (event: Event) => setAppearance((event as CustomEvent<Appearance>).detail)
    window.addEventListener('finora-appearance-sync', sync)
    return () => window.removeEventListener('finora-appearance-sync', sync)
  }, [])

  function update(next: Appearance) {
    setAppearance(next)
    // CustomEvent: 직접 이름을 지은 브라우저 이벤트. detail에 원하는 값을 실어 보낸다.
    // index.html 스크립트가 이 이벤트를 받아 바로 화면에 적용한다
    window.dispatchEvent(new CustomEvent('finora-appearance', { detail: next }))
    try {
      localStorage.setItem(STORAGE_KEY, JSON.stringify(next))
      setStorageError(false)
    } catch {
      // 시크릿 모드·저장소 차단 등. 지금 화면에는 적용됐지만 다음 방문엔 유지되지 않는다
      setStorageError(true)
    }
  }

  return (
    <SettingsCard
      icon={Palette}
      tone="pink"
      title="화면 설정"
      description="이 브라우저에서 사용할 화면 모드와 포인트 색상을 선택하세요."
    >
      {/* PC에서는 모드와 색을 나란히, 좁으면 위아래로 */}
      <div className="grid gap-6 lg:grid-cols-2">
        {/* fieldset + legend: 라디오 묶음에 제목을 붙이는 HTML 기본 방법. 화면 낭독기가 "화면 모드, 시스템"처럼 읽어준다 */}
        <fieldset>
          <legend className="mb-3 text-sm font-semibold">화면 모드</legend>
          <div className="flex flex-wrap gap-2">
            {modes.map(({ value, label, icon: Icon }) => (
              // has-checked: 안에 있는 라디오가 선택됐을 때만 적용되는 Tailwind 조건 (CSS :has(:checked)).
              //   label 전체가 버튼처럼 보이고, 선택된 것만 옅은 포인트 색 배경이 된다
              <label
                key={value}
                className="flex min-h-11 cursor-pointer items-center gap-2 rounded-lg border px-4 text-sm has-checked:border-primary has-checked:bg-primary/10 has-checked:text-primary"
              >
                <input
                  type="radio"
                  name="appearance-mode"
                  value={value}
                  checked={appearance.mode === value}
                  onChange={() => update({ ...appearance, mode: value })}
                  className="accent-primary"
                />
                <Icon className="size-4" aria-hidden="true" />
                {label}
              </label>
            ))}
          </div>
        </fieldset>
        <fieldset>
          <legend className="mb-3 text-sm font-semibold">포인트 색상</legend>
          <div className="flex flex-wrap gap-2">
            {accents.map(({ value, label }) => (
              <label
                key={value}
                className="flex min-h-11 cursor-pointer items-center gap-2 rounded-lg border px-4 text-sm has-checked:border-primary has-checked:bg-primary/10"
              >
                <input
                  type="radio"
                  name="appearance-accent"
                  value={value}
                  checked={appearance.accent === value}
                  // { ...appearance, accent: value }: 기존 값을 복사하고 accent만 바꾼 새 객체 (원본은 고치지 않는다)
                  onChange={() => update({ ...appearance, accent: value })}
                  className="accent-primary"
                />
                {/* 색 견본 동그라미. 색 값은 index.css의 appearance-swatch-* 클래스에 있다 */}
                <span aria-hidden="true" className={`appearance-swatch-${value} size-4 rounded-full`} />
                {label}
              </label>
            ))}
          </div>
        </fieldset>
        {storageError && (
          <p role="alert" className="text-sm text-destructive">
            브라우저 저장소를 사용할 수 없어 다음 방문에 설정이 유지되지 않을 수 있습니다.
          </p>
        )}
      </div>
    </SettingsCard>
  )
}
