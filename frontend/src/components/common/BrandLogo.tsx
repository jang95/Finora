import { cn } from '@/lib/utils'

// Finora 로고: 파란 사각형 안의 "F" + 이름. 사이드 메뉴(MainLayout)와 로그인 화면(AuthLayout)에서 같이 쓴다.
// 이미지 파일 대신 글자와 Tailwind 색상 토큰으로 그려서 다크 모드에서도 색이 자동으로 바뀐다.
function BrandLogo({ className }: { className?: string }) {
  return (
    <span className={cn('flex items-center gap-2.5', className)}>
      {/* aria-hidden: 화면 낭독기가 "F 피노라"처럼 두 번 읽지 않도록 장식용 글자는 숨긴다 */}
      <span
        aria-hidden="true"
        className="flex size-8 items-center justify-center rounded-lg bg-primary text-base font-extrabold text-primary-foreground"
      >
        F
      </span>
      <span className="text-lg font-bold tracking-tight">Finora</span>
    </span>
  )
}

export default BrandLogo
