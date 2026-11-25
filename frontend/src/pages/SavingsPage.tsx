// 저금 화면 (결정 D24). 이번 단계는 메뉴와 주소(/savings)만 연결한다.
// 목록·등록 폼은 다음 단계에서 이 파일에 채운다.
function SavingsPage() {
  return (
    <div className="flex flex-col gap-6">
      <h1 className="text-2xl font-bold">저금</h1>
      <p className="text-muted-foreground">자유저금·적금·예금 목록이 여기에 표시될 예정입니다.</p>
    </div>
  )
}

export default SavingsPage
