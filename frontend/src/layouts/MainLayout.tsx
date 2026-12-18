import {
  ChartPie,
  LayoutDashboard,
  Landmark,
  PiggyBank,
  ReceiptText,
  Settings,
  TrendingUp,
} from 'lucide-react'
import { NavLink, Outlet, ScrollRestoration } from 'react-router'
import BrandLogo from '@/components/common/BrandLogo'
import { cn } from '@/lib/utils'

// hideOnMobile: 모바일 하단 탭에서는 숨기고 PC 사이드 메뉴에만 보여준다.
// 하단 탭을 6칸으로 유지하려고 투자를 뺐다 (결정 D25). 모바일에서는 자산 화면의 "주식" 칸과
// 대시보드 투자 카드로 투자 화면에 들어간다 (결정 D31)
const menus = [
  { to: '/', label: '대시보드', icon: LayoutDashboard },
  { to: '/transactions', label: '가계부', icon: ReceiptText },
  { to: '/savings', label: '저금', icon: PiggyBank },
  { to: '/assets', label: '자산', icon: Landmark },
  { to: '/investments', label: '투자', icon: TrendingUp, hideOnMobile: true },
  { to: '/statistics', label: '통계', icon: ChartPie },
  { to: '/settings', label: '설정', icon: Settings },
]

// 로그인 후 화면의 공통 골격. 메뉴는 고정, <Outlet />에 현재 주소의 페이지가 들어간다.
// 모바일: 하단 탭 / md(768px) 이상: 왼쪽 사이드 메뉴
// 모바일 하단 탭은 반투명 + 배경 흐림(backdrop-blur, "글래스" 효과): 스크롤하면 내용이 탭 뒤로 비쳐 보여
// 탭이 화면 위에 떠 있다는 것을 알려준다. 흐림은 이렇게 "겹친 층"을 보여줄 때만 쓴다 (장식용으로 쓰지 않음).
// pb-[env(safe-area-inset-bottom)]: 아이폰 홈 바 같은 화면 아래 제스처 영역만큼 띄워서 탭이 가려지지 않게 한다.
function MainLayout() {
  return (
    <div className="flex min-h-svh">
      <nav
        aria-label="주 메뉴"
        className="fixed inset-x-0 bottom-0 z-10 border-t bg-sidebar/85 pb-[env(safe-area-inset-bottom)] backdrop-blur-lg md:sticky md:top-0 md:h-svh md:w-60 md:shrink-0 md:border-t-0 md:border-r md:bg-sidebar md:px-4 md:py-6 md:backdrop-blur-none"
      >
        <BrandLogo className="mb-8 hidden px-2 md:flex" />
        <ul className="flex md:flex-col md:gap-1">
          {menus.map(({ to, label, icon: Icon, hideOnMobile }) => (
            // hidden: 기본(모바일)에서 숨김 → md:block: 768px 이상에서 다시 보임
            // hideOnMobile이 없는 메뉴는 `undefined && ...` = undefined가 되고, cn은 false/undefined를 그냥 무시한다
            <li key={to} className={cn('flex-1', hideOnMobile && 'hidden md:block')}>
              <NavLink
                to={to}
                end={to === '/'}
                className={({ isActive }) =>
                  cn(
                    // min-h-14: 손가락으로 누르기 쉬운 높이(56px, 최소 44px 이상 권장). transition-colors: 색이 부드럽게 바뀜
                    'flex min-h-14 flex-col items-center justify-center gap-1 text-xs font-medium transition-colors md:min-h-0 md:flex-row md:justify-start md:gap-3 md:rounded-lg md:px-3 md:py-2.5 md:text-sm',
                    // 선택된 메뉴: 진한 색으로 꽉 채우지 않고 primary를 10%만 깐 옅은 배경 + primary 글자 (요즘 많이 쓰는 방식)
                    // bg-primary/10 = primary 색을 투명도 10%로
                    isActive
                      ? 'text-primary md:bg-primary/15 md:font-semibold md:shadow-[inset_3px_0_0_var(--primary)]'
                      : 'text-muted-foreground hover:text-foreground md:hover:bg-sidebar-accent',
                  )
                }
              >
                <Icon className="size-5" />
                {label}
              </NavLink>
            </li>
          ))}
        </ul>
      </nav>
      {/* max-w-6xl + mx-auto: 아주 넓은 모니터에서 내용이 끝없이 늘어나지 않고 가운데에 모이게 한다.
          pb-28: 모바일에서 마지막 내용이 하단 탭에 가려지지 않도록 아래 여백을 탭 높이보다 크게 둔다 */}
      <main className="min-w-0 flex-1 px-4 pt-5 pb-28 md:px-8 md:py-8">
        {/* 2xl(1536px) 이상에서는 최대 폭도 한 단계(max-w-7xl) 넓힌다 (index.css의 큰 화면 글자 확대와 함께) */}
        <div className="mx-auto w-full max-w-6xl 2xl:max-w-7xl">
          <Outlet />
        </div>
      </main>
      {/* ScrollRestoration(React Router): 다른 메뉴로 가면 맨 위부터 보여주고,
          브라우저 "뒤로 가기"로 돌아오면 전에 보던 위치로 되돌려 준다. 없으면 이전 화면의 스크롤 위치가 그대로 남는다 */}
      <ScrollRestoration />
    </div>
  )
}

export default MainLayout
