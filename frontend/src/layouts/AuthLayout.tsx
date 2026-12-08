import { Outlet } from 'react-router'
import BrandLogo from '@/components/common/BrandLogo'
import { Card, CardContent, CardHeader } from '@/components/ui/card'

// 로그인·회원가입 화면의 골격. 메뉴 없이 가운데 카드 안에 폼만 보여준다.
// 바탕은 앱 전체와 같은 bg-background(밝은 회색), 카드는 흰색이라 카드가 떠 보인다.
function AuthLayout() {
  return (
    <main className="flex min-h-svh items-center justify-center bg-background p-4">
      <Card className="w-full max-w-sm py-8">
        <CardHeader className="items-center px-8">
          <BrandLogo className="justify-center" />
          <p className="text-center text-sm text-muted-foreground">우리 가족 돈 관리</p>
        </CardHeader>
        <CardContent className="px-8">
          <Outlet />
        </CardContent>
      </Card>
    </main>
  )
}

export default AuthLayout
