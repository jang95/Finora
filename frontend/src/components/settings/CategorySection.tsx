import { Fragment, useEffect, useRef, useState, type FormEvent } from 'react'
import { ChevronDown, ChevronRight, Plus, type LucideIcon } from 'lucide-react'
import SettingsCard from '@/components/settings/SettingsCard'
import type { Tone } from '@/lib/tones'
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from '@/components/ui/alert-dialog'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { MAX_CATEGORY_DEPTH, type Category } from '@/types/category'
import { flattenCategoryTree } from '@/utils/categoryTree'

// 단계별 들여쓰기 (대분류 · 중분류 · 소분류). Tailwind는 코드에 그대로 적힌 클래스 이름만 CSS로 만들기 때문에
// `pl-${n}`처럼 조합하지 않고 완성된 이름을 표로 둔다.
const INDENT_BY_DEPTH: Record<number, string> = { 1: 'pl-3', 2: 'pl-8', 3: 'pl-13' }
// 계층마다 줄 배경·왼쪽 막대·글자를 다르게 해서 들여쓰기만 보지 않아도 단계를 바로 알 수 있게 한다.
//   대분류: 포인트 색을 옅게 깐 배경 + 진한 막대 + 굵은 글자
//   중분류: 카드와 같은 흰 배경 + 중간 막대 + 보통 글자
//   소분류: 회색 배경 + 옅은 막대 + 작은 회색 글자
// border-l-4: 왼쪽 테두리만 4px. border-l-primary/40: 그 테두리 색을 primary 40% 투명도로
const ROW_STYLE_BY_DEPTH: Record<number, string> = {
  1: 'border-l-4 border-l-primary bg-primary/10',
  2: 'border-l-4 border-l-primary/40 bg-card',
  3: 'border-l-4 border-l-primary/15 bg-muted/60',
}
const NAME_STYLE_BY_DEPTH: Record<number, string> = {
  1: 'font-semibold',
  2: 'text-sm font-medium',
  3: 'text-sm text-muted-foreground',
}

// 목록 높이: 항상 5줄. 지출·수입 카드 높이가 같아지고, 넘치는 줄은 목록 안에서 스크롤한다.
//   한 줄 = 버튼 2.75rem(size-11) + 위아래 여백 1rem(py-2) = 3.75rem → 5줄 18.75rem + 줄 사이 선 4px + 위아래 테두리 2px
// calc(): 단위가 다른 값(rem, px)을 CSS가 계산하게 한다. Tailwind [ ] 안에서는 띄어쓰기 대신 _
const LIST_HEIGHT = 'h-[calc(18.75rem_+_6px)]'

interface CategorySectionProps {
  title: string
  // 머리글 아이콘과 색 (지출 빨강 ↗ / 수입 초록 ↙, 거래 목록과 같은 모양)
  icon: LucideIcon
  tone: Tone
  categories: Category[]
  // 저장·삭제는 부모(SettingsPage)가 service로 처리한다. 실패하면 에러를 던지고, 여기서 받아 메시지를 보여준다.
  // parentId가 있으면 그 아래 하위 분류로 추가한다
  onAdd: (name: string, parentId?: number) => Promise<void>
  onRename: (id: number, name: string) => Promise<void>
  onDelete: (id: number) => Promise<void>
}

// 수입 또는 지출 카테고리 한 묶음: 트리 목록 + 하위 분류 추가 + 이름 변경 + 삭제 + 대분류 추가 (결정 D23)
function CategorySection({ title, icon, tone, categories, onAdd, onRename, onDelete }: CategorySectionProps) {
  const [newName, setNewName] = useState('')
  // 이름을 고치는 중인 카테고리 id. null이면 고치는 중인 것이 없다 (한 번에 하나만 고친다)
  const [editingId, setEditingId] = useState<number | null>(null)
  const [editingName, setEditingName] = useState('')
  // 하위 분류를 추가하는 중인 상위 카테고리 id. 그 줄 바로 아래에 입력칸이 열린다
  const [addingParentId, setAddingParentId] = useState<number | null>(null)
  const [childName, setChildName] = useState('')
  const [error, setError] = useState('')
  const [isSaving, setIsSaving] = useState(false)
  // 처음에는 하위 분류를 접어 목록이 길어져도 대분류를 빠르게 찾을 수 있다.
  const [expandedIds, setExpandedIds] = useState<Set<number>>(() => new Set())
  const byId = new Map(categories.map((category) => [category.id, category]))
  const childCounts = new Map<number, number>()
  for (const category of categories) {
    if (category.parentId !== null && byId.has(category.parentId)) {
      childCounts.set(category.parentId, (childCounts.get(category.parentId) ?? 0) + 1)
    }
  }
  const visibleRows = flattenCategoryTree(categories).filter(({ category }) => {
    let parent = category.parentId === null ? undefined : byId.get(category.parentId)
    while (parent) {
      if (!expandedIds.has(parent.id)) return false
      parent = parent.parentId === null ? undefined : byId.get(parent.parentId)
    }
    return true
  })

  function toggleChildren(id: number) {
    setExpandedIds((previous) => {
      const next = new Set(previous)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })
  }

  // 새 대분류는 맨 아래에 생긴다. 목록이 5줄 높이라 가려질 수 있어서, 추가한 뒤 끝까지 스크롤해 보여준다.
  // [useRef] 화면을 다시 그리지 않고 값을 기억하는 상자. .current로 읽고 쓴다.
  //   listRef: <ul ref={listRef}>로 연결하면 실제 HTML 요소가 들어온다 (스크롤 위치를 직접 바꿀 때 필요)
  //   scrollToEndRef: "다음에 목록이 바뀌면 끝으로 스크롤" 표시
  const listRef = useRef<HTMLUListElement>(null)
  const scrollToEndRef = useRef(false)
  // useEffect는 화면이 그려진 뒤에 실행되므로, 이때는 새 줄까지 포함한 높이(scrollHeight)를 알 수 있다
  useEffect(() => {
    if (!scrollToEndRef.current) return
    scrollToEndRef.current = false
    listRef.current?.scrollTo({ top: listRef.current.scrollHeight })
  }, [categories.length])

  // 추가·변경·삭제가 모두 "저장 중 표시 → 실행 → 실패하면 메시지"로 같아서 한 함수로 묶었다.
  // action: 실행할 작업을 함수로 받는다 (C#에서 Func<Task>를 넘기는 것과 같다)
  async function run(action: () => Promise<void>): Promise<boolean> {
    setError('')
    setIsSaving(true)
    try {
      await action()
      return true
    } catch (e) {
      // [catch의 e] JS는 Error가 아닌 값도 throw할 수 있어서 e의 타입은 unknown이다.
      //   instanceof Error로 확인한 뒤에야 e.message를 쓸 수 있다 (C#의 catch (Exception e)와 다른 점)
      setError(e instanceof Error ? e.message : '저장하지 못했습니다.')
      return false
    } finally {
      setIsSaving(false)
    }
  }

  async function handleAdd(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const name = newName.trim()
    // required는 공백만 입력해도 통과시키므로 여기서 한 번 더 확인한다
    if (name === '') {
      setError('카테고리 이름을 입력하세요.')
      return
    }
    scrollToEndRef.current = true
    if (await run(() => onAdd(name))) setNewName('')
    else scrollToEndRef.current = false
  }

  function startEdit(category: Category) {
    setError('')
    setAddingParentId(null)
    setEditingId(category.id)
    setEditingName(category.name)
  }

  // 이름 수정과 하위 분류 추가는 동시에 하나만 열어 둔다
  function startAddChild(parentId: number) {
    setError('')
    setEditingId(null)
    setAddingParentId(parentId)
    setChildName('')
  }

  function cancelAddChild() {
    setAddingParentId(null)
    setError('')
  }

  async function handleAddChild(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const name = childName.trim()
    if (addingParentId === null) return
    if (name === '') {
      setError('카테고리 이름을 입력하세요.')
      return
    }
    const parentId = addingParentId
    if (await run(() => onAdd(name, parentId))) {
      setExpandedIds((previous) => new Set(previous).add(parentId))
      setAddingParentId(null)
    }
  }

  // 취소하면 고치던 중에 난 오류 문구도 같이 지운다
  function cancelEdit() {
    setEditingId(null)
    setError('')
  }

  async function handleRename(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const name = editingName.trim()
    if (editingId === null) return
    if (name === '') {
      setError('카테고리 이름을 입력하세요.')
      return
    }
    if (await run(() => onRename(editingId, name))) setEditingId(null)
  }

  return (
    <SettingsCard icon={icon} tone={tone} title={title} description={`${categories.length}개`}>
      <div className="flex flex-col gap-4">
        {categories.length === 0 ? (
          <p className={`flex items-center justify-center rounded-md border text-sm text-muted-foreground ${LIST_HEIGHT}`}>
            카테고리가 없습니다.
          </p>
        ) : (
          <ul
            ref={listRef}
            className={`divide-y overflow-y-auto rounded-md border [scrollbar-color:var(--muted-foreground)_transparent] [scrollbar-width:thin] ${LIST_HEIGHT}`}
          >
            {/* 부모 바로 아래에 자식이 오도록 펼친 순서. depth만큼 들여 써서 트리처럼 보인다.
                overflow-y-auto: 5줄을 넘을 때만 세로 스크롤이 생긴다. 줄 배경이 둥근 모서리 밖으로 나가는 것도 함께 잘라준다 */}
            {visibleRows.map(({ category, depth }) => (
              // [Fragment] 한 카테고리마다 <li>를 2개(카테고리 줄 + 하위 추가 입력칸)까지 돌려주려고 감싼다.
              //   <>...</>와 같지만 key를 붙여야 해서 이름을 쓴다. 화면에는 아무 태그도 남지 않는다
              <Fragment key={category.id}>
                <li className={`flex items-center gap-1 py-2 pr-2 ${INDENT_BY_DEPTH[depth]} ${ROW_STYLE_BY_DEPTH[depth]}`}>
                  {editingId === category.id ? (
                    // 고치는 중인 줄만 입력칸으로 바꾼다. Enter로 저장된다 (form 안의 submit 버튼)
                    <form onSubmit={handleRename} className="flex flex-1 items-center gap-2">
                      <Input
                        aria-label="카테고리 이름"
                        autoFocus
                        required
                        maxLength={20}
                        value={editingName}
                        onChange={(event) => setEditingName(event.target.value)}
                      />
                      <Button type="submit" size="sm" disabled={isSaving}>
                        저장
                      </Button>
                      <Button type="button" size="sm" variant="ghost" onClick={cancelEdit}>
                        취소
                      </Button>
                    </form>
                  ) : (
                    <>
                      {childCounts.has(category.id) ? (
                        <Button
                          type="button"
                          size="icon-sm"
                          variant="ghost"
                          className="size-11 shrink-0"
                          aria-expanded={expandedIds.has(category.id)}
                          aria-label={`${category.name} 하위 분류 ${expandedIds.has(category.id) ? '접기' : '펼치기'} (${childCounts.get(category.id)}개)`}
                          disabled={editingId !== null || addingParentId !== null}
                          onClick={() => toggleChildren(category.id)}
                        >
                          {expandedIds.has(category.id) ? <ChevronDown /> : <ChevronRight />}
                        </Button>
                      ) : <span aria-hidden="true" className="size-11 shrink-0" />}
                      {/* flex-1: 남은 폭을 모두 차지해서 버튼들을 오른쪽 끝으로 민다 */}
                      <span className={`min-w-0 flex-1 break-words ${NAME_STYLE_BY_DEPTH[depth]}`}>
                        {category.name}
                        {childCounts.has(category.id) && <span className="ml-1 text-xs font-normal text-muted-foreground">{childCounts.get(category.id)}</span>}
                      </span>
                      {/* 소분류(3단계) 아래에는 더 나눌 수 없어서 버튼을 숨긴다 */}
                      {depth < MAX_CATEGORY_DEPTH && (
                        <Button
                          size="icon-sm"
                          variant="ghost"
                          aria-label={`'${category.name}' 아래에 하위 분류 추가`}
                          title="하위 분류 추가"
                          onClick={() => startAddChild(category.id)}
                        >
                          <Plus />
                        </Button>
                      )}
                      <Button size="sm" variant="ghost" onClick={() => startEdit(category)}>
                        수정
                      </Button>
                      {/* 삭제 확인 창 설명은 TransactionFormDialog 참고 */}
                      <AlertDialog>
                        <AlertDialogTrigger asChild>
                          <Button size="sm" variant="ghost" className="text-destructive" disabled={isSaving}>
                            삭제
                          </Button>
                        </AlertDialogTrigger>
                        <AlertDialogContent>
                          <AlertDialogHeader>
                            <AlertDialogTitle>'{category.name}' 카테고리를 삭제할까요?</AlertDialogTitle>
                            <AlertDialogDescription>
                              거래에서 사용 중이거나 하위 분류가 있는 카테고리는 삭제할 수 없습니다.
                            </AlertDialogDescription>
                          </AlertDialogHeader>
                          <AlertDialogFooter>
                            <AlertDialogCancel>취소</AlertDialogCancel>
                            <AlertDialogAction variant="destructive" onClick={() => run(() => onDelete(category.id))}>
                              삭제
                            </AlertDialogAction>
                          </AlertDialogFooter>
                        </AlertDialogContent>
                      </AlertDialog>
                    </>
                  )}
                </li>
                {addingParentId === category.id && (
                  // 상위 카테고리 바로 아래, 한 단계 더 들여 쓴 자리에 입력칸을 연다
                  <li className={`py-2 pr-2 ${INDENT_BY_DEPTH[depth + 1]}`}>
                    <form onSubmit={handleAddChild} className="flex items-center gap-2">
                      <Input
                        aria-label={`'${category.name}'의 하위 분류 이름`}
                        placeholder={`'${category.name}' 하위 분류 이름`}
                        autoFocus
                        required
                        maxLength={20}
                        value={childName}
                        onChange={(event) => setChildName(event.target.value)}
                      />
                      <Button type="submit" size="sm" disabled={isSaving}>
                        추가
                      </Button>
                      <Button type="button" size="sm" variant="ghost" onClick={cancelAddChild}>
                        취소
                      </Button>
                    </form>
                  </li>
                )}
              </Fragment>
            ))}
          </ul>
        )}

        {/* role="alert": 메시지가 나타나면 화면낭독기가 바로 읽어준다 */}
        {error && (
          <p role="alert" className="text-sm text-destructive">
            {error}
          </p>
        )}

        <form onSubmit={handleAdd} className="flex gap-2">
          <Input
            aria-label={`새 ${title} 이름`}
            placeholder="새 대분류 이름"
            required
            maxLength={20}
            value={newName}
            onChange={(event) => setNewName(event.target.value)}
          />
          <Button type="submit" disabled={isSaving} className="shrink-0">
            추가
          </Button>
        </form>
      </div>
    </SettingsCard>
  )
}

export default CategorySection
