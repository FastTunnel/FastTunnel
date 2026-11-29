import type { FormEvent } from 'react'
import { useCallback, useEffect, useState } from 'react'
import { ShieldCheck, Smartphone, KeyRound, LogOut, MonitorSmartphone, Trash2 } from 'lucide-react'
import { ControlError, controlAuth } from '@/api/gateway'
import type { Profile, SessionRow, TotpSetup } from '@/api/gateway'
import { CopyValue } from '@/components/CopyValue'
import { Badge, Empty, Hint, Panel, describeError, prompt, toast, useAction, useBrowserTitle } from '@/components/ui'
import { Alert, AlertDescription } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Skeleton } from '@/components/ui/skeleton'

/**
 * C 端「账号与安全」页：全部走控制面 /v1/auth 的真实端点，不展示任何后端没给的信息。
 *
 * 邮箱、是否启用两步验证、账号状态都来自 GET auth/profile；会话列表来自 auth/sessions，
 * 当前浏览器所在会话由后端标记 current，不允许在这里下线自己，否则会把用户当场锁在门外。
 */

const statusLabels: Record<string, { text: string; tone: string }> = {
  active: { text: '正常', tone: 'ok' },
  pendingVerification: { text: '待验证邮箱', tone: 'warn' },
  locked: { text: '已锁定', tone: 'err' },
  suspended: { text: '已停用', tone: 'err' },
  deleted: { text: '已注销', tone: 'neutral' },
}

const allowTwoFactorEnrollment = false

function when(value: string | null): string {
  return value ? new Date(value).toLocaleString('zh-CN', { hour12: false }) : '—'
}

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
  const [setup, setSetup] = useState<TotpSetup | null>(null)
  const [loading, setLoading] = useState(true)
  const [fatal, setFatal] = useState('')
  const [tick, setTick] = useState(0)

  const [curPw, setCurPw] = useState('')
  const [newPw, setNewPw] = useState('')
  const [confirmPw, setConfirmPw] = useState('')
  const [totpCode, setTotpCode] = useState('')
  const [disablePw, setDisablePw] = useState('')

  const { busy, run } = useAction(() => setTick((value) => value + 1))

  useEffect(() => {
    const abort = new AbortController()
    let alive = true
    setLoading(true)
    setFatal('')
    void (async () => {
      try {
        const [prof, sess] = await Promise.all([controlAuth.profile(abort.signal), controlAuth.sessions(abort.signal)])
        if (!alive) return
        setProfile(prof)
        setSessions(sess.items)
      } catch (reason) {
        if (abort.signal.aborted || !alive) return
        if (reason instanceof ControlError && reason.unauthorized) return
        setFatal(describeError(reason) || '无法加载账号信息')
      } finally {
        if (alive) setLoading(false)
      }
    })()
    return () => { alive = false; abort.abort() }
  }, [tick])

  const reload = useCallback(() => setTick((value) => value + 1), [])

  async function changePassword(event: FormEvent) {
    event.preventDefault()
    if (newPw !== confirmPw) { toast('两次输入的新密码不一致', 'warn'); return }
    const ok = await run('修改密码', () => controlAuth.changePassword(curPw, newPw))
    if (ok) { setCurPw(''); setNewPw(''); setConfirmPw('') }
  }

  async function beginTotp() {
    await run('生成验证器密钥', async () => { setSetup(await controlAuth.totpBegin()) })
  }

  async function confirmTotp(event: FormEvent) {
    event.preventDefault()
    const ok = await run('启用两步验证', async () => { await controlAuth.totpConfirm(totpCode); setSetup(null); setTotpCode('') })
    if (ok) reload()
  }

  async function disableTotp(event: FormEvent) {
    event.preventDefault()
    const ok = await run('关闭两步验证', async () => { await controlAuth.totpDisable(disablePw); setDisablePw('') })
    if (ok) reload()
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

  const otherSessions = sessions.filter((row) => !row.current && row.active)
  const currentSession = sessions.find((row) => row.current)

  return (
    <div className="grid gap-6">
      <div className="grid gap-1">
        <h2 className="text-lg font-semibold tracking-tight">账号与安全</h2>
        <Hint>管理登录凭据、两步验证与已登录的设备。这里操作的是你的云账号，与节点管理台的管理员账号不是同一套。</Hint>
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
          <Panel title="账号信息" action={<KeyRound className="size-4 text-muted-foreground" />}>
            <div className="grid gap-2 sm:grid-cols-2">
              <div className="grid gap-1"><span className="text-xs text-muted-foreground">邮箱</span><span className="break-all text-sm">{profile?.email ?? '—'}</span></div>
              <div className="grid gap-1"><span className="text-xs text-muted-foreground">昵称</span><span className="text-sm">{profile?.displayName || '未设置'}</span></div>
              <div className="grid gap-1"><span className="text-xs text-muted-foreground">账号状态</span>
                <span>{profile && <Badge tone={statusLabels[profile.status]?.tone ?? 'neutral'}>{statusLabels[profile.status]?.text ?? profile.status}</Badge>}</span>
              </div>
              <div className="grid gap-1"><span className="text-xs text-muted-foreground">两步验证</span>
                <span>{profile?.twoFactorEnabled ? <Badge tone="ok">已启用</Badge> : <Badge tone="info">{allowTwoFactorEnrollment ? '未启用' : '暂未开放'}</Badge>}</span>
              </div>
            </div>
            {profile && !profile.emailConfirmed && (
              <Hint className="text-warn">邮箱尚未验证，部分功能（如创建入口）可能受限，请前往邮箱完成验证。</Hint>
            )}
          </Panel>

          <Panel title="修改密码">
            <form className="grid gap-3" onSubmit={changePassword}>
              <div className="grid gap-2"><Label htmlFor="cur">当前密码</Label><Input id="cur" type="password" autoComplete="current-password" value={curPw} onChange={(e) => setCurPw(e.target.value)} required /></div>
              <div className="grid gap-2 sm:grid-cols-2">
                <div className="grid gap-2"><Label htmlFor="new">新密码</Label><Input id="new" type="password" autoComplete="new-password" value={newPw} onChange={(e) => setNewPw(e.target.value)} required /></div>
                <div className="grid gap-2"><Label htmlFor="confirm">确认新密码</Label><Input id="confirm" type="password" autoComplete="new-password" value={confirmPw} onChange={(e) => setConfirmPw(e.target.value)} required /></div>
              </div>
              <div className="flex items-center justify-between gap-2">
                <Hint>修改密码后其它设备会自动下线，只有当前浏览器保持登录。</Hint>
                <Button type="submit" disabled={busy || !curPw || !newPw}>{busy ? '提交中…' : '更新密码'}</Button>
              </div>
            </form>
          </Panel>

          <Panel title="两步验证" action={<Smartphone className="size-4 text-muted-foreground" />}>
            {profile?.twoFactorEnabled ? (
              <div className="grid gap-3">
                <div className="flex items-center gap-2 text-sm"><ShieldCheck className="size-4 text-primary" />登录时需要额外输入验证器动态码，账号更安全。</div>
                <form className="flex flex-wrap items-end gap-2" onSubmit={disableTotp}>
                  <div className="grid min-w-52 flex-1 gap-2"><Label htmlFor="off">输入当前密码以关闭</Label><Input id="off" type="password" autoComplete="current-password" value={disablePw} onChange={(e) => setDisablePw(e.target.value)} required /></div>
                  <Button type="submit" variant="destructive" disabled={busy || !disablePw}>关闭两步验证</Button>
                </form>
              </div>
            ) : !allowTwoFactorEnrollment ? (
              <Hint>两步验证暂不开放新开通。</Hint>
            ) : setup ? (
              <div className="grid gap-3">
                <Hint>用任意验证器 App（如 Google Authenticator、1Password）扫描添加：先把下面的密钥或链接导入 App，再回填 App 生成的 6 位动态码完成启用。</Hint>
                <div className="grid gap-2">
                  <span className="text-xs text-muted-foreground">密钥（手动输入用）</span>
                  <CopyValue label="复制密钥" value={setup.secret} />
                </div>
                <div className="grid gap-2">
                  <span className="text-xs text-muted-foreground">otpauth 链接</span>
                  <CopyValue label="复制链接" value={setup.uri} />
                </div>
                <form className="flex flex-wrap items-end gap-2" onSubmit={confirmTotp}>
                  <div className="grid min-w-40 flex-1 gap-2"><Label htmlFor="code">动态码</Label><Input id="code" inputMode="numeric" autoComplete="one-time-password" placeholder="123456" value={totpCode} onChange={(e) => setTotpCode(e.target.value)} required /></div>
                  <Button type="submit" disabled={busy || totpCode.length < 6}>{busy ? '验证中…' : '确认启用'}</Button>
                  <Button type="button" variant="ghost" onClick={() => { setSetup(null); setTotpCode('') }}>取消</Button>
                </form>
              </div>
            ) : (
              <div className="flex flex-wrap items-center justify-between gap-2">
                <Hint>为账号增加一层保护：启用后每次登录都要输入验证器动态码。</Hint>
                <Button onClick={beginTotp} disabled={busy}>{busy ? '处理中…' : '启用两步验证'}</Button>
              </div>
            )}
          </Panel>

          <Panel title="登录设备" action={<MonitorSmartphone className="size-4 text-muted-foreground" />}>
            {otherSessions.length ? (
              <ul className="grid gap-2">
                {currentSession && (
                  <li className="flex items-center justify-between gap-3 rounded-md border border-primary/30 bg-muted/30 px-3 py-2 text-sm">
                    <span className="flex min-w-0 items-center gap-2"><MonitorSmartphone className="size-4 shrink-0 text-muted-foreground" /><span className="truncate">{briefAgent(currentSession.userAgent)}</span><Badge tone="ok">当前设备</Badge></span>
                    <span className="shrink-0 text-xs text-muted-foreground">{currentSession.ip ? `${currentSession.ip} · ` : ''}最近 {when(currentSession.lastUsedAt)}</span>
                  </li>
                )}
                {otherSessions.map((row) => (
                  <li key={row.id} className="flex items-center justify-between gap-3 rounded-md border px-3 py-2 text-sm">
                    <span className="flex min-w-0 items-center gap-2">
                      <MonitorSmartphone className="size-4 shrink-0 text-muted-foreground" />
                      <span className="truncate">{briefAgent(row.userAgent)}</span>
                      {row.ip && <span className="hidden shrink-0 text-xs text-muted-foreground sm:inline">{row.ip}</span>}
                    </span>
                    <span className="flex shrink-0 items-center gap-2">
                      <span className="text-xs text-muted-foreground">最近 {when(row.lastUsedAt)}</span>
                      <Button variant="ghost" size="sm" disabled={busy} onClick={() => void revoke(row)}><LogOut />下线</Button>
                    </span>
                  </li>
                ))}
              </ul>
            ) : (
              <div className="grid gap-2">
                {currentSession && (
                  <div className="flex items-center justify-between gap-3 rounded-md border border-primary/30 bg-muted/30 px-3 py-2 text-sm">
                    <span className="flex items-center gap-2"><MonitorSmartphone className="size-4 text-muted-foreground" />当前设备</span>
                    <span className="text-xs text-muted-foreground">{currentSession.ip ? `${currentSession.ip} · ` : ''}最近 {when(currentSession.lastUsedAt)}</span>
                  </div>
                )}
                <Empty>没有其他设备在用这个账号登录。</Empty>
              </div>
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
    </div>
  )
}
