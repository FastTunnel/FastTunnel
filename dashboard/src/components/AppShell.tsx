import { useEffect, useMemo, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { NavLink, useLocation, useNavigate } from 'react-router-dom'
import { Menu, Moon, Search, Sun } from 'lucide-react'
import type { LucideIcon } from 'lucide-react'
import { useTheme } from 'next-themes'
import { BrandMark } from './BrandMark'
import { cn } from '@/lib/utils'
import { Dialog, DialogContent, DialogTitle } from './ui/dialog'
import { Sheet, SheetContent, SheetTitle } from './ui/sheet'

/**
 * C 端与节点台共用的外壳：顶栏（品牌 / 居中搜索 / 右侧动作）+ 左侧一级导航 + 内容容器。
 * 视觉参照千问办公学院：纯白底、无分割线、选中项用 #EAEAEA 圆角块，内容区最大 1400px 居中。
 * 两个身份平面只提供各自的导航项和右侧动作，不再各自拼一套顶栏与侧栏。
 */

export interface ShellNavItem {
  to: string
  label: string
  icon: LucideIcon
  /** 搜索面板里的补充说明，例如「设备台账 / 已入网设备」。 */
  hint?: string
  /** 仅精确匹配时点亮（概览独占根路径）。 */
  end?: boolean
}

export interface ShellBrand {
  name: string
  suffix?: string
  home: string
}

function useActive() {
  const path = useLocation().pathname
  return (item: ShellNavItem) => (item.end ? path === item.to : path === item.to || path.startsWith(`${item.to}/`))
}

function NavRow({ item, active, onNavigate }: { item: ShellNavItem; active: boolean; onNavigate?: () => void }) {
  const Icon = item.icon
  return (
    <NavLink
      to={item.to}
      end={item.end}
      onClick={onNavigate}
      aria-current={active ? 'page' : undefined}
      className={cn(
        'flex h-11 items-center gap-3 rounded-xl px-3.5 text-[15px] transition-colors',
        active ? 'bg-sidebar-accent font-medium text-foreground' : 'text-foreground/75 hover:bg-muted',
      )}
    >
      <Icon className={cn('size-[18px] shrink-0', active ? 'text-foreground' : 'text-muted-foreground')} strokeWidth={1.75} />
      <span className="truncate">{item.label}</span>
    </NavLink>
  )
}

function ThemeToggle() {
  const { resolvedTheme, setTheme } = useTheme()
  const dark = resolvedTheme === 'dark'
  const label = dark ? '切换到亮色模式' : '切换到暗色模式'
  return (
    <button
      type="button"
      aria-label={label}
      title={label}
      onClick={() => setTheme(dark ? 'light' : 'dark')}
      className="grid size-9 place-items-center rounded-full text-muted-foreground transition-colors hover:bg-muted hover:text-foreground"
    >
      {dark ? <Sun className="size-[18px]" strokeWidth={1.75} /> : <Moon className="size-[18px]" strokeWidth={1.75} />}
    </button>
  )
}

function SearchBody({ items, onDone }: { items: ShellNavItem[]; onDone: () => void }) {
  const navigate = useNavigate()
  const [query, setQuery] = useState('')
  const [cursor, setCursor] = useState(0)

  const matches = useMemo(() => {
    const keyword = query.trim().toLowerCase()
    if (!keyword) return items
    return items.filter((item) => `${item.label} ${item.hint ?? ''}`.toLowerCase().includes(keyword))
  }, [items, query])

  function go(item: ShellNavItem | undefined) {
    if (!item) return
    onDone()
    navigate(item.to)
  }

  return (
    <DialogContent className="top-[16%] max-w-[560px] translate-y-0 gap-0 overflow-hidden rounded-3xl p-0 shadow-[0_18px_60px_-20px_rgba(16,24,20,0.35)]" showCloseButton={false}>
        <DialogTitle className="sr-only">搜索页面</DialogTitle>
        <div className="flex items-center gap-3 border-b border-border px-4">
          <Search className="size-4 shrink-0 text-subtle" />
          <input
            autoFocus
            value={query}
            onChange={(event) => {
              setQuery(event.target.value)
              setCursor(0)
            }}
            onKeyDown={(event) => {
              if (event.key === 'ArrowDown') {
                event.preventDefault()
                setCursor((value) => Math.min(value + 1, matches.length - 1))
              } else if (event.key === 'ArrowUp') {
                event.preventDefault()
                setCursor((value) => Math.max(value - 1, 0))
              } else if (event.key === 'Enter') {
                event.preventDefault()
                go(matches[cursor])
              }
            }}
            placeholder="搜索页面、功能…"
            aria-label="搜索页面"
            className="h-14 flex-1 bg-transparent text-[15px] text-foreground outline-none placeholder:text-subtle"
          />
          <kbd className="rounded-md border border-border bg-background px-1.5 py-0.5 text-[11px] text-subtle">Esc</kbd>
        </div>
        <ul className="max-h-[320px] overflow-y-auto p-2">
          {matches.map((item, index) => {
            const Icon = item.icon
            return (
              <li key={item.to}>
                <button
                  type="button"
                  onMouseEnter={() => setCursor(index)}
                  onClick={() => go(item)}
                  className={cn(
                    'flex w-full items-center gap-3 rounded-xl px-3 py-2.5 text-left text-sm transition-colors',
                    index === cursor ? 'bg-accent text-foreground' : 'text-foreground/75',
                  )}
                >
                  <Icon className="size-4 shrink-0 text-muted-foreground" strokeWidth={1.75} />
                  <span className="truncate font-medium">{item.label}</span>
                  {item.hint && <span className="ml-auto truncate pl-3 text-xs text-muted-foreground">{item.hint}</span>}
                </button>
              </li>
            )
          })}
          {!matches.length && <li className="px-3 py-8 text-center text-sm text-muted-foreground">没有匹配的页面</li>}
        </ul>
      </DialogContent>
  )
}

function SearchPanel({ open, onOpenChange, items }: { open: boolean; onOpenChange: (open: boolean) => void; items: ShellNavItem[] }) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      {open && <SearchBody items={items} onDone={() => onOpenChange(false)} />}
    </Dialog>
  )
}

export function AppShell({
  brand,
  items,
  actions,
  children,
}: {
  brand: ShellBrand
  items: ShellNavItem[]
  actions?: ReactNode
  children: ReactNode
}) {
  const isActive = useActive()
  const path = useLocation().pathname
  const scrollRef = useRef<HTMLElement>(null)
  const [searchOpen, setSearchOpen] = useState(false)
  const [drawerOpen, setDrawerOpen] = useState(false)

  // 内容区自己滚动，切页时把滚动位置收回顶部（原先由 Portal 外壳负责）。
  useEffect(() => {
    scrollRef.current?.scrollTo({ top: 0 })
  }, [path])

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key.toLowerCase() === 'k' && (event.metaKey || event.ctrlKey)) {
        event.preventDefault()
        setSearchOpen(true)
      }
    }
    window.addEventListener('keydown', onKeyDown)
    return () => window.removeEventListener('keydown', onKeyDown)
  }, [])

  return (
    <div className="flex h-dvh min-h-0 flex-col overflow-hidden bg-background">
      <header className="relative z-20 flex h-[72px] shrink-0 items-center gap-2 px-4 md:px-6 lg:px-8">
        <button
          type="button"
          aria-label="打开导航"
          onClick={() => setDrawerOpen(true)}
          className="grid size-9 place-items-center rounded-lg text-foreground/75 transition-colors hover:bg-muted md:hidden"
        >
          <Menu className="size-5" />
        </button>
        <NavLink to={brand.home} className="flex min-w-0 items-center gap-2.5 md:w-[264px]">
          <BrandMark className="size-7 shrink-0 fill-brand" />
          <span className="whitespace-nowrap text-[18px] font-semibold tracking-tight text-foreground">{brand.name}</span>
          {brand.suffix && (
            <>
              <span aria-hidden className="mx-1 hidden h-4 w-px shrink-0 bg-border sm:block" />
              <span className="hidden whitespace-nowrap text-[16px] font-normal text-muted-foreground sm:block">{brand.suffix}</span>
            </>
          )}
        </NavLink>
        <div className="pointer-events-none absolute inset-x-0 hidden justify-center lg:flex">
          <button
            type="button"
            onClick={() => setSearchOpen(true)}
            className="pointer-events-auto flex h-9 w-[420px] items-center gap-2.5 rounded-full bg-muted pl-4 pr-2 text-left text-sm text-subtle transition-colors hover:bg-accent"
          >
            <Search className="size-4 shrink-0" />
            <span>搜索页面、功能…</span>
            <kbd className="ml-auto rounded-md border border-border bg-background px-1.5 py-0.5 font-sans text-[11px] text-subtle">⌘K</kbd>
          </button>
        </div>
        <div className="ml-auto flex shrink-0 items-center gap-1.5">
          <ThemeToggle />
          {actions}
        </div>
      </header>

      <div className="flex min-h-0 flex-1">
        <nav aria-label="主导航" className="hidden w-[264px] shrink-0 flex-col overflow-y-auto px-3.5 pb-6 pt-6 md:flex">
          <ul className="flex flex-col gap-1">
            {items.map((item) => (
              <li key={item.to}>
                <NavRow item={item} active={isActive(item)} />
              </li>
            ))}
          </ul>
        </nav>
        <main ref={scrollRef} className="min-w-0 flex-1 overflow-y-auto overscroll-y-contain">
          <div className="mx-auto flex w-full max-w-[1480px] flex-col gap-6 px-4 py-8 sm:px-6 lg:px-10 lg:py-12">{children}</div>
        </main>
      </div>

      <Sheet open={drawerOpen} onOpenChange={setDrawerOpen}>
        <SheetContent side="left" className="w-[272px] gap-0 border-r border-border bg-background p-0" showCloseButton>
          <SheetTitle className="sr-only">主导航</SheetTitle>
          <div className="flex h-[72px] items-center px-5">
            <BrandMark className="mr-2.5 size-6 fill-brand" />
            <span className="text-base font-semibold">{brand.name}</span>
          </div>
          <nav aria-label="主导航（移动端）" className="flex flex-1 flex-col px-3.5">
            <ul className="flex flex-col gap-1">
              {items.map((item) => (
                <li key={item.to}>
                  <NavRow item={item} active={isActive(item)} onNavigate={() => setDrawerOpen(false)} />
                </li>
              ))}
            </ul>
          </nav>
        </SheetContent>
      </Sheet>

      <SearchPanel open={searchOpen} onOpenChange={setSearchOpen} items={items} />
    </div>
  )
}

export function PageTitle({ title, desc, action }: { title: string; desc?: string; action?: ReactNode }) {
  return (
    <div className="flex flex-wrap items-start justify-between gap-4">
      <div className="min-w-0 space-y-2">
        <h1 className="text-[30px] font-semibold leading-[1.2] tracking-[-0.02em] text-foreground md:text-[38px]">{title}</h1>
        {desc && <p className="max-w-2xl text-[15px] leading-6 text-muted-foreground">{desc}</p>}
      </div>
      {action && <div className="flex shrink-0 flex-wrap items-center gap-2">{action}</div>}
    </div>
  )
}