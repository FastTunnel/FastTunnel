import { useCallback, useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { CloudOff, Info, LogIn, RefreshCw } from 'lucide-react'
import { Alert, AlertDescription } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { ControlError, controlAuth, setControlUnauthorizedHandler } from '@/api/gateway'
import type { Me, Workspace } from '@/api/gateway'

/**
 * 云控制面（`/v1`）的浏览器会话。
 *
 * 它与自托管服务端的 JWT 登录（`/api` + `/login`）是两套身份平面：这里只认控制面的会话 Cookie，
 * 401 时留在本页给出登录卡，而不是跳到自托管登录页，否则用户会在两个后端之间来回打转。
 */

const lastTenantKey = 'fasttunnel.control.tenant'
export type AccountPhase = 'checking' | 'anonymous' | 'offline' | 'ready'

export interface GatewayAccount {
  phase: AccountPhase
  me: Me | null
  tenant: Workspace | null
  message: string
  busy: boolean
  reload: () => void
  signIn: (email: string, password: string, code: string) => Promise<string>
  signOut: () => Promise<void>
  selectTenant: (id: string) => void
}

export function useGatewayAccount(enabled = true): GatewayAccount {
  const [phase, setPhase] = useState<AccountPhase>(enabled ? 'checking' : 'ready')
  const [me, setMe] = useState<Me | null>(null)
  const [message, setMessage] = useState('')
  const [saved, setSaved] = useState(() => localStorage.getItem(lastTenantKey) ?? '')

  const load = useCallback(async (signal?: AbortSignal) => {
    if (!enabled) return
    setPhase('checking')
    setMessage('')
    try {
      const value = await controlAuth.me(signal)
      // 控制面没部署时节点回的是空数据，别把 TypeError 甩给用户
      if (!value?.workspaces) {
        setMe(null)
        setPhase('offline')
        setMessage('控制面未返回账号信息：本页需要 FastTunnel.Control 的 /v1 接口，当前节点没有部署它。')
        return
      }
      setMe(value)
      if (!value.workspaces.length) {
        setPhase('anonymous')
        setMessage('该账号还没有可访问的工作空间，请联系运营开通。')
      } else {
        setPhase('ready')
      }
    } catch (reason) {
      if (signal?.aborted) return
      if (reason instanceof ControlError && reason.unauthorized) {
        setMe(null)
        setPhase('anonymous')
        setMessage('')
      } else {
        setPhase('offline')
        setMessage(reason instanceof Error ? reason.message : '无法连接控制面')
      }
    }
  }, [enabled])

  useEffect(() => {
    // 令牌轮换或会话过期后，任何一次 401 都要把页面切回登录态。
    setControlUnauthorizedHandler(() => setPhase('anonymous'))
    const abort = new AbortController()
    load(abort.signal)
    return () => {
      abort.abort()
      setControlUnauthorizedHandler(() => {})
    }
  }, [load])

  const tenant = me?.workspaces.find((item) => item.id === saved || item.slug === saved) ?? me?.workspaces[0] ?? null

  return {
    phase,
    me,
    tenant,
    message,
    busy: phase === 'checking',
    reload: () => load(),
    async signIn(email, password, code) {
      try {
        await controlAuth.login(email, password, code)
        await load()
        return ''
      } catch (reason) {
        return reason instanceof Error ? reason.message : '登录失败'
      }
    },
    async signOut() {
      await controlAuth.logout().catch(() => undefined)
      setMe(null)
      setPhase('anonymous')
    },
    selectTenant(id) {
      setSaved(id)
      localStorage.setItem(lastTenantKey, id)
    },
  }
}

export function SignIn({ onSubmit }: { onSubmit: (email: string, password: string, code: string) => Promise<string> }) {
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [code, setCode] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    setBusy(true)
    setError(await onSubmit(email.trim(), password, code.trim()))
    setBusy(false)
  }

  return <Card className="max-w-md">
    <CardHeader><CardTitle>登录云控制面</CardTitle><CardDescription>域名与 TCP 地址由控制面按工作空间管理，需要一个控制面会话。</CardDescription></CardHeader>
    <CardContent><form className="grid gap-3" onSubmit={submit}>
      <div className="grid gap-2"><Label htmlFor="control-email">邮箱</Label><Input id="control-email" type="email" autoComplete="username" value={email} onChange={(event) => setEmail(event.target.value)} required /></div>
      <div className="grid gap-2"><Label htmlFor="control-password">密码</Label><Input id="control-password" type="password" autoComplete="current-password" value={password} onChange={(event) => setPassword(event.target.value)} required /></div>
      <div className="grid gap-2"><Label htmlFor="control-code">两步验证码（未启用可留空）</Label><Input id="control-code" inputMode="numeric" autoComplete="one-time-password" className="w-40" value={code} onChange={(event) => setCode(event.target.value)} /></div>
      {error && <p className="text-sm text-destructive" role="alert">{error}</p>}
      <Button type="submit" disabled={busy}>{busy ? '正在登录…' : <><LogIn />登录</>}</Button>
    </form></CardContent>
  </Card>
}

export function AccountBar({ account }: { account: GatewayAccount }) {
  const { tenant, me } = account
  return <div className="flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
    {me && <span>{me.accountId ? `账号 ${me.accountId.slice(0, 8)}` : ''}</span>}
    {(me?.workspaces.length ?? 0) > 1 && tenant && <Select value={tenant.id} onValueChange={account.selectTenant}>
      <SelectTrigger className="h-8 w-52" aria-label="选择工作空间"><SelectValue /></SelectTrigger>
      <SelectContent>{me?.workspaces.map((item) => <SelectItem key={item.id} value={item.id}>{item.name} · {item.role}</SelectItem>)}</SelectContent>
    </Select>}
    {tenant && <Badge variant="secondary">{tenant.name}</Badge>}
    {tenant && !tenant.tcpEnabled && <Badge variant="outline">TCP 地址未开放</Badge>}
    <Button variant="ghost" size="sm" onClick={account.signOut}>退出</Button>
  </div>
}

export function AccountGate({ account }: { account: GatewayAccount }) {
  if (account.phase === 'checking') return <p className="text-sm text-muted-foreground" role="status">正在确认控制面会话…</p>
  if (account.phase === 'anonymous') {
    return <div className="grid gap-3">
      {account.message && <Alert><Info /><AlertDescription>{account.message}</AlertDescription></Alert>}
      <SignIn onSubmit={account.signIn} />
    </div>
  }
  return <Alert variant="destructive">
    <CloudOff />
    <AlertDescription>
      <p>{account.message || '控制面暂时不可用。'}</p>
      <p className="text-muted-foreground">页面通过 /v1 直连控制面；本地开发请先启动控制面并设置 FT_GATEWAY_API_TARGET，或用 VITE_FT_GATEWAY_PREVIEW=1 走预览模式。</p>
      <Button variant="outline" size="sm" onClick={account.reload}><RefreshCw />重试</Button>
    </AlertDescription>
  </Alert>
}
