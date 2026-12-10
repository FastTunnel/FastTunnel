import { useCallback, useEffect, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { Info } from 'lucide-react'
import { toast as notify } from 'sonner'
import { useTheme } from 'next-themes'
import { ApiError } from '../api/client'
import { cn } from '@/lib/utils'
import { Alert, AlertDescription } from './ui/alert'
import { Badge as BadgePrimitive } from './ui/badge'
import type { BadgeProps } from './ui/badge'
import { Button } from './ui/button'
import { Card, CardAction, CardContent, CardHeader, CardTitle } from './ui/card'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from './ui/dialog'
import { Input } from './ui/input'
import { Label } from './ui/label'
import { Table as TableRoot, TableBody, TableCell, TableHead, TableHeader, TableRow } from './ui/table'
import { Toaster as SonnerToaster } from './ui/sonner'

/**
 * 节点管理各页共用的外壳：全部转发到 `components/ui/*` 原语，页面不再自带样式类。
 * 保留这批短名是为了让页面只写业务，不重复拼 Card/Table/Dialog 的层级。
 */

/* ---------------------------------- 提示 ---------------------------------- */

/**
 * 浏览器标签标题。同一份产物既服务 C 端首页也服务节点管理台，
 * index.html 里只能写一个默认值，进入哪一侧就由哪一侧的外壳改写。
 */
export function useBrowserTitle(title: string) {
  useEffect(() => { document.title = title }, [title])
}

export type ToastKind = 'ok' | 'warn' | 'err'

export function toast(text: string, kind: ToastKind = 'ok') {
  if (kind === 'err') notify.error(text)
  else if (kind === 'warn') notify.warning(text)
  else notify.success(text)
}

export function describeError(error: unknown): string {
  if (error instanceof ApiError || error instanceof Error) return error.message
  return String(error)
}

export function Toaster() {
  const { resolvedTheme } = useTheme()
  return <SonnerToaster theme={resolvedTheme === 'dark' ? 'dark' : 'light'} position="bottom-right" />
}

/* --------------------------------- 状态条 --------------------------------- */

export function StatusBar({
  loading,
  error,
  refreshedAt,
  busy,
  onRetry,
}: {
  loading?: boolean
  error?: string
  refreshedAt?: number
  busy?: boolean
  onRetry?: () => void
}) {
  return (
    <>
      {loading && <p className="text-sm text-muted-foreground" role="status">加载中…</p>}
      {error && (
        <Alert variant="destructive">
          <Info />
          <AlertDescription className="flex flex-wrap items-center gap-3">
            <span>{error}</span>
            {onRetry && (
              <Button variant="outline" size="sm" onClick={onRetry}>
                重试
              </Button>
            )}
          </AlertDescription>
        </Alert>
      )}
      {refreshedAt ? (
        <p className="text-sm text-muted-foreground" role="status">已同步 {new Date(refreshedAt).toLocaleTimeString('zh-CN')}</p>
      ) : null}
      {busy ? (
        <p className="text-sm text-muted-foreground" role="status">提交中…</p>
      ) : null}
    </>
  )
}

/* ---------------------------------- 布局 ---------------------------------- */

export function Panel({ title, action, children }: { title: string; action?: ReactNode; children: ReactNode }) {
  return (
    <Card className="min-w-0">
      <CardHeader>
        <CardTitle>{title}</CardTitle>
        {action && <CardAction>{action}</CardAction>}
      </CardHeader>
      <CardContent className="grid gap-3">{children}</CardContent>
    </Card>
  )
}

const toneVariants: Record<string, BadgeProps['variant']> = {
  neutral: 'secondary',
  info: 'outline',
  ok: 'default',
  warn: 'warn',
  err: 'destructive',
}

export function Badge({ tone = 'neutral', children }: { tone?: string; children: ReactNode }) {
  return <BadgePrimitive variant={toneVariants[tone] ?? 'secondary'}>{children}</BadgePrimitive>
}

export function Empty({ children }: { children: ReactNode }) {
  return <p className="px-3 py-10 text-center text-sm text-muted-foreground">{children}</p>
}

export function Hint({ children, className }: { children: ReactNode; className?: string }) {
  return <p className={cn('text-sm text-muted-foreground', className)}>{children}</p>
}

/** ID、主机名、端口这类机器值：等宽且必须能在窄列里断开，不能撑破表格。 */
export function Mono({ children, className }: { children: ReactNode; className?: string }) {
  return <span className={cn('break-all font-mono text-xs', className)}>{children}</span>
}

export interface StatItem {
  label: string
  value: string
  hint?: string
  to?: string
}

export function Stats({ items }: { items: StatItem[] }) {
  return (
    <div className="grid min-w-0 grid-cols-2 gap-3 md:grid-cols-3 xl:grid-cols-5">
      {items.map((item) => {
        const card = (
          <Card className="min-w-0 gap-0 py-0 transition-colors hover:border-foreground/20">
            <CardContent className="grid gap-1.5 px-5 py-5">
              <span className="text-[13px] text-muted-foreground">{item.label}</span>
              <strong className="text-[28px] font-semibold leading-none tracking-tight tabular-nums">{item.value}</strong>
              {item.hint && <em className="text-xs text-subtle not-italic">{item.hint}</em>}
            </CardContent>
          </Card>
        )
        return item.to ? (
          <Link key={item.label} to={item.to} className="min-w-0 no-underline">
            {card}
          </Link>
        ) : (
          <div key={item.label} className="min-w-0">
            {card}
          </div>
        )
      })}
    </div>
  )
}

/* ---------------------------------- 表格 ---------------------------------- */

export interface Column<T> {
  key: string
  header: string
  render: (row: T) => ReactNode
  width?: string
  /** 等宽字体列：ID、主机名、端口这类值。 */
  mono?: boolean
}

export function Table<T>({ rows, columns, rowKey }: { rows: T[]; columns: Column<T>[]; rowKey: (row: T) => string }) {
  return (
    <div className="min-w-0 overflow-x-auto rounded-2xl border border-border">
      <TableRoot>
        <TableHeader>
          <TableRow>
            {columns.map((column) => (
              <TableHead key={column.key} style={column.width ? { width: column.width } : undefined}>
                {column.header}
              </TableHead>
            ))}
          </TableRow>
        </TableHeader>
        <TableBody>
          {rows.map((row) => (
            <TableRow key={rowKey(row)}>
              {columns.map((column) => (
                <TableCell key={column.key} className={column.mono ? 'font-mono text-xs' : undefined}>
                  {column.render(row)}
                </TableCell>
              ))}
            </TableRow>
          ))}
          {!rows.length && (
            <TableRow>
              <TableCell colSpan={columns.length} className="h-24 text-center text-muted-foreground">
                暂无数据
              </TableCell>
            </TableRow>
          )}
        </TableBody>
      </TableRoot>
    </div>
  )
}

/* ---------------------------------- 弹窗 ---------------------------------- */

export interface PromptOptions {
  title: string
  body?: string
  label?: string
  placeholder?: string
  value?: string
  confirmText?: string
  danger?: boolean
  /** 允许留空直接确认，用于「原因（可选）」这类输入。 */
  optional?: boolean
}

export interface PromptResult {
  ok: boolean
  value: string
}

let showPrompt: ((options: PromptOptions) => Promise<PromptResult>) | null = null

export function prompt(options: PromptOptions): Promise<PromptResult> {
  if (!showPrompt) return Promise.resolve({ ok: false, value: '' })
  return showPrompt(options)
}

export function PromptHost() {
  const [state, setState] = useState<(PromptOptions & { value: string }) | null>(null)
  const resolver = useRef<((result: PromptResult) => void) | null>(null)
  const inputRef = useRef<HTMLInputElement>(null)

  useEffect(() => {
    showPrompt = (options) =>
      new Promise((resolve) => {
        resolver.current = resolve
        setState({ ...options, value: options.value ?? '' })
      })
    return () => {
      showPrompt = null
    }
  }, [])

  useEffect(() => {
    if (state) inputRef.current?.focus()
  }, [state])

  const settle = (ok: boolean) => {
    resolver.current?.({ ok, value: state?.value ?? '' })
    resolver.current = null
    setState(null)
  }

  return (
    <Dialog open={Boolean(state)} onOpenChange={(open) => !open && settle(false)}>
      {state && (
        <DialogContent>
          <DialogHeader>
            <DialogTitle>{state.title}</DialogTitle>
            {state.body && <DialogDescription>{state.body}</DialogDescription>}
          </DialogHeader>
          {state.label && (
            <div className="grid gap-2">
              <Label htmlFor="prompt-input">{state.label}</Label>
              <Input
                ref={inputRef}
                id="prompt-input"
                value={state.value}
                placeholder={state.placeholder ?? ''}
                onChange={(event) => setState({ ...state, value: event.target.value })}
                onKeyDown={(event) => event.key === 'Enter' && (!state.label || state.optional || state.value.trim().length > 0) && settle(true)}
              />
            </div>
          )}
          <DialogFooter>
            <Button variant="outline" onClick={() => settle(false)}>
              取消
            </Button>
            <Button
              variant={state.danger ? 'destructive' : 'default'}
              disabled={state.label !== undefined && !state.optional && state.value.trim().length === 0}
              onClick={() => settle(true)}
            >
              {state.confirmText ?? '确定'}
            </Button>
          </DialogFooter>
        </DialogContent>
      )}
    </Dialog>
  )
}

/* -------------------------------- 异步动作 -------------------------------- */

/** 把「点击 → 调用 → 成功/失败提示」收敛成一个函数，避免每个按钮各写一遍 try/catch。 */
export function useAction(done?: () => void) {
  const [busy, setBusy] = useState(false)
  const run = useCallback(
    async (name: string, fn: () => Promise<unknown>) => {
      setBusy(true)
      try {
        await fn()
        toast(`${name}已完成`)
        done?.()
        return true
      } catch (error) {
        toast(`${name}失败：${describeError(error)}`, 'err')
        return false
      } finally {
        setBusy(false)
      }
    },
    [done],
  )
  return { busy, run }
}
