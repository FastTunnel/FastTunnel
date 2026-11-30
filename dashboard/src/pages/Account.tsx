import type { FormEvent } from 'react'
import { useCallback, useEffect, useRef, useState } from 'react'
import { CircleUser, KeyRound, LogOut, MonitorSmartphone, Trash2 } from 'lucide-react'
import { ControlError, controlAuth } from '@/api/gateway'
import type { Profile, SessionRow } from '@/api/gateway'
import { Badge, Empty, Hint, Panel, describeError, prompt, toast, useAction, useBrowserTitle } from '@/components/ui'
import { Pager } from '@/components/Pager'
import { Alert, AlertDescription } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Skeleton } from '@/components/ui/skeleton'

/**
 * C 端「账号与安全」页：全部走控制面 /v1/auth 的真实端点，不展示任何后端没给的信息。
 *
 * 邮箱、账号状态都来自 GET auth/profile；会话列表来自 auth/sessions，按页取，
 * 当前浏览器所在会话由后端标记 current 并固定排在第一页第一条，不允许在这里下线自己，
 * 否则会把用户当场锁在门外。
 */

const statusLabels: Record<string, { text: string; tone: string }> = {
  active: { text: '正常', tone: 'ok' },
  pendingVerification: { text: '待验证邮箱', tone: 'warn' },
  locked: { text: '已锁定', tone: 'err' },
  suspended: { text: '已停用', tone: 'err' },
  deleted: { text: '已注销', tone: 'neutral' },
}

function when(value: string | null): string {
  return value ? new Date(value).toLocaleString('zh-CN', { hour12: false }) : '—'
}

/** 每页 6 条：同一台机器反复登录会各占一行，一屏之内要能看完当前设备与最近几台。 */
const PAGE_SIZE = 6

function briefAgent(ua: string | null): string {
  if (!ua) return '未知设备'
  if (/edg/i.test(ua)) return 'Edge'
  if (/chrome/i.test(ua)) return 'Chrome'
  if (/firefox/i.test(ua)) return 'Firefox'
  if (/safari/i.test(ua)) return 'Safari'
  return ua.slice(0, 24)
}

export default function AccountSecurity() {
  useBrowserTitle('FastTunnel 云服务门户')
  const [profile, setProfile] = useState<Profile | null>(null)
  const [sessions, setSessions] = useState<SessionRow[]>([])
  const [total, setTotal] = useState(0)
  const [page, setPage] = useState(1)
  const [loading, setLoading] = useState(true)
  const [fatal, setFatal] = useState('')
  const [tick, setTick] = useState(0)
  const loaded = useRef(false)

  const [curPw, setCurPw] = useState('')
  const [newPw, setNewPw] = useState('')
  const [confirmPw, setConfirmPw] = useState('')
  const [pwOpen, setPwOpen] = useState(false)

  const { busy, run } = useAction(() => setTick((value) => value + 1))

  useEffect(() => {
    const abort = new AbortController()
    let alive = true
    // 只在首次进页面时铺骨架屏；翻页时保留旧行直到新数据到位，否则每点一次上下页整页都在闪。
    if (!loaded.current) setLoading(true)
    setFatal('')
    void (async () => {
      try {
        const [prof, sess] = await Promise.all([controlAuth.profile(abort.signal), controlAuth.sessions((page - 1) * PAGE_SIZE, PAGE_SIZE, abort.signal)])
        if (!alive) return
        setProfile(prof)
        setSessions(sess.items)
        setTotal(sess.total)
        loaded.current = true
      } catch (reason) {
        if (abort.signal.aborted || !alive) return
        if (reason instanceof ControlError && reason.unauthorized) return
        setFatal(describeError(reason) || '无法加载账号信息')
      } finally {
        if (alive) setLoading(false)
      }
    })()
    return () => { alive = false; abort.abort() }
  }, [tick, page])

  const reload = useCallback(() => setTick((value) => value + 1), [])

  async function changePassword(event: FormEvent) {
    event.preventDefault()
    if (newPw !== confirmPw) { toast('两次输入的新密码不一致', 'warn'); return }
    const ok = await run('修改密码', () => controlAuth.changePassword(curPw, newPw))
    // 成功才关弹窗并清空输入；失败留在弹窗里直接改。
    if (ok) { setCurPw(''); setNewPw(''); setConfirmPw(''); setPwOpen(false) }
  }

  function closePwDialog(open: boolean) {
    setPwOpen(open)
    if (!open && !busy) { setCurPw(''); setNewPw(''); setConfirmPw('') }
  }

  async function revoke(row: SessionRow) {
    const result = await prompt({ title: '下线这台设备？', body: `${briefAgent(row.userAgent)}${row.ip ? ` · ${row.ip}` : ''}，该设备需要重新登录才能继续使用。`, confirmText: '下线', danger: true })
    if (!result.ok) return
    await run('下线设备', () => controlAuth.revokeSession(row.id))
  }

  async function requestDeletion() {
    const result = await prompt({ title: '申请注销账号？', body: '控制面会向你的邮箱发送一封确认邮件，点击其中的链接才会永久删除账号及其工作空间、设备与入口，且不可撤销。', confirmText: '发送确认邮件', danger: true })
    if (!result.ok) return
    await run('发送注销邮件', async () => { const value = await controlAuth.requestDeletion(); if (value?.message) toast(value.message) })
  }

  const pages = Math.max(1, Math.ceil(total / PAGE_SIZE))

  return (
    <div className="grid gap-6">
      <div className="grid gap-1">
        <h2 className="text-lg font-semibold tracking-tight">账号与安全</h2>
        <Hint>管理登录凭据与已登录的设备。这里操作的是你的云账号，与节点管理台的管理员账号不是同一套。</Hint>
      </div>

      {fatal && (
        <Alert variant="destructive">
          <AlertDescription>
            <p>{fatal}</p>
            <Button variant="outline" size="sm" onClick={reload}>重试</Button>
          </AlertDescription>
        </Alert>
      )}

      {loading ? (
        <div className="grid gap-3">{Array.from({ length: 3 }).map((_, index) => <Skeleton key={index} className="h-40 w-full" />)}</div>
      ) : (
        <>
          <Panel title="账号信息" action={<CircleUser className="size-4 text-muted-foreground" />}>
            <div className="grid gap-2 sm:grid-cols-2">
              <div className="grid gap-1"><span className="text-xs text-muted-foreground">邮箱</span><span className="break-all text-sm">{profile?.email ?? '—'}</span></div>
              <div className="grid gap-1"><span className="text-xs text-muted-foreground">昵称</span><span className="text-sm">{profile?.displayName || '未设置'}</span></div>
              <div className="grid gap-1"><span className="text-xs text-muted-foreground">账号状态</span>
                <span>{profile && <Badge tone={statusLabels[profile.status]?.tone ?? 'neutral'}>{statusLabels[profile.status]?.text ?? profile.status}</Badge>}</span>
              </div>
            </div>
            {profile && !profile.emailConfirmed && (
              <Hint className="text-warn">邮箱尚未验证，部分功能（如创建入口）可能受限，请前往邮箱完成验证。</Hint>
            )}
          </Panel>

          <Panel title="登录密码" action={<KeyRound className="size-4 text-muted-foreground" />}>
            <div className="flex flex-wrap items-center justify-between gap-2">
              <Hint>修改密码后其它设备会自动下线，只有当前浏览器保持登录。</Hint>
              <Button disabled={busy} onClick={() => setPwOpen(true)}>修改密码</Button>
            </div>
          </Panel>

          <Panel title="登录设备" action={<MonitorSmartphone className="size-4 text-muted-foreground" />}>
            {sessions.length ? (
              <div className="grid gap-3">
                <ul className="grid gap-2">
                  {sessions.map((row) => (
                    <li key={row.id} className={`flex items-center justify-between gap-3 rounded-md border px-3 py-2 text-sm${row.current ? ' border-primary/30 bg-muted/30' : ''}`}>
                      <span className="flex min-w-0 items-center gap-2">
                        <MonitorSmartphone className="size-4 shrink-0 text-muted-foreground" />
                        <span className="truncate">{briefAgent(row.userAgent)}</span>
                        {row.current && <Badge tone="ok">当前设备</Badge>}
                        {row.ip && <span className="hidden shrink-0 text-xs text-muted-foreground sm:inline">{row.ip}</span>}
                      </span>
                      <span className="flex shrink-0 items-center gap-2">
                        <span className="text-xs text-muted-foreground">最近 {when(row.lastUsedAt)}</span>
                        {/* 只有还能拿来换令牌的会话才给「下线」；已撤销和已过期的行是历史，标状态而不是给动作。 */}
                        {!row.current && row.active && <Button variant="ghost" size="sm" disabled={busy} onClick={() => void revoke(row)}><LogOut />下线</Button>}
                        {!row.current && !row.active && <Badge tone="neutral">{row.revokedAt ? '已下线' : '已过期'}</Badge>}
                      </span>
                    </li>
                  ))}
                </ul>
                <Pager page={page} pages={pages} shown={sessions.length} total={total} onPage={setPage} />
              </div>
            ) : (
              <Empty>还没有登录记录。</Empty>
            )}
          </Panel>

          <Panel title="注销账号">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <Hint>永久删除账号及其所有工作空间、入口与设备凭据。此操作需通过邮箱二次确认，且不可撤销。</Hint>
              <Button variant="destructive" disabled={busy} onClick={requestDeletion}><Trash2 />申请注销</Button>
            </div>
          </Panel>
        </>
      )}

      <Dialog open={pwOpen} onOpenChange={closePwDialog}>
        <DialogContent showCloseButton={!busy} onEscapeKeyDown={(e) => { if (busy) e.preventDefault() }} onInteractOutside={(e) => { if (busy) e.preventDefault() }}>
          <DialogHeader>
            <DialogTitle>修改密码</DialogTitle>
            <DialogDescription>修改成功后其它设备会自动下线，只有当前浏览器保持登录。</DialogDescription>
          </DialogHeader>
          <form className="grid gap-3" onSubmit={changePassword}>
            <div className="grid gap-2"><Label htmlFor="cur">当前密码</Label><Input id="cur" type="password" autoComplete="current-password" value={curPw} onChange={(e) => setCurPw(e.target.value)} required /></div>
            <div className="grid gap-2 sm:grid-cols-2">
              <div className="grid gap-2"><Label htmlFor="new">新密码</Label><Input id="new" type="password" autoComplete="new-password" value={newPw} onChange={(e) => setNewPw(e.target.value)} required /></div>
              <div className="grid gap-2"><Label htmlFor="confirm">确认新密码</Label><Input id="confirm" type="password" autoComplete="new-password" value={confirmPw} onChange={(e) => setConfirmPw(e.target.value)} required /></div>
            </div>
            <DialogFooter>
              <Button type="button" variant="outline" disabled={busy} onClick={() => closePwDialog(false)}>取消</Button>
              <Button type="submit" disabled={busy || !curPw || !newPw}>{busy ? '提交中…' : '更新密码'}</Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>
    </div>
  )
}
