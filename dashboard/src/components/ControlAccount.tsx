import { createContext, useCallback, useContext, useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import { useNavigate } from 'react-router-dom'
import { Loader2 } from 'lucide-react'
import { BrandMark } from '@/components/BrandMark'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { ControlError, controlAuth, gatewayPreview, setControlUnauthorizedHandler } from '@/api/gateway'
import type { Me, Workspace } from '@/api/gateway'
import { Home } from '@/pages/Home'

/**
 * 云控制面（`/v1`）的浏览器会话。
 *
 * 它与自托管服务端的 JWT 登录（`/api` + `/admin/login`）是两套身份平面：这里只认控制面的会话 Cookie，
 * 401 时把会话层置为未登录，由官网上的登录弹框（LoginDialog）承接，而不是跳到自托管登录页，
 * 否则用户会在两个后端之间来回打转。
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
  signIn: (email: string, password: string) => Promise<string>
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
    // 令牌轮换或会话过期后，任何一次 401 都要把页面切回未登录态。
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
    async signIn(email, password) {
      try {
        await controlAuth.login(email, password)
        await load()
        return ''
      } catch (reason) {
        return reason instanceof Error ? reason.message : '登录失败'
      }
    },
    async signOut() {
      // 先本地落到未登录态：退出按钮必须立刻有反馈，不能等远端会话注销的往返；
      // 通知服务端失败也只影响别的设备是否需要重新登录，本机已经不再带着会话。
      setMe(null)
      setPhase('anonymous')
      await controlAuth.logout().catch(() => undefined)
    },
    selectTenant(id) {
      setSaved(id)
      localStorage.setItem(lastTenantKey, id)
    },
  }
}

export function AccountBar({ account, showSignOut = true }: { account: GatewayAccount; showSignOut?: boolean }) {
  const { tenant, me } = account
  return <div className="flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
    {me && <span>{me.accountId ? `账号 ${me.accountId.slice(0, 8)}` : ''}</span>}
    {(me?.workspaces.length ?? 0) > 1 && tenant && <Select value={tenant.id} onValueChange={account.selectTenant}>
      <SelectTrigger className="h-8 w-52" aria-label="选择工作空间"><SelectValue /></SelectTrigger>
      <SelectContent>{me?.workspaces.map((item) => <SelectItem key={item.id} value={item.id}>{item.name} · {item.role}</SelectItem>)}</SelectContent>
    </Select>}
    {tenant && <Badge variant="secondary">{tenant.name}</Badge>}
    {tenant && !tenant.tcpEnabled && <Badge variant="outline">TCP 地址未开放</Badge>}
    {showSignOut && <Button variant="ghost" size="sm" onClick={account.signOut}>退出</Button>}
  </div>
}

const AccountContext = createContext<GatewayAccount | null>(null)

/** 会话由路由层的 SessionGate 持有且只持一份，页面从这里取，避免同一个 /v1/auth/me 被打两次。 */
export function useAccount(): GatewayAccount {
  const account = useContext(AccountContext)
  if (!account) throw new Error('useAccount 必须在 SessionGate 内使用')
  return account
}

/**
 * 控制台路由的入场门：会话建立后放行到控制台外壳；未登录或控制面离线时，
 * 直接以官网首页作背景并默认弹开登录框——登录成功后同一处渲染原本要访问的页面，
 * 关闭弹框则回到官网首页，不再出现单独的裸登录页。
 */
export function SessionGate({ children }: { children: ReactNode }) {
  const account = useGatewayAccount(!gatewayPreview)
  const navigate = useNavigate()

  if (account.phase === 'ready') {
    return <AccountContext.Provider value={account}>{children}</AccountContext.Provider>
  }

  if (account.phase === 'checking') {
    return (
      <main className="grid min-h-svh place-items-center bg-[#f7f7f5]">
        <div className="flex flex-col items-center gap-3" role="status">
          <BrandMark className="size-9 fill-[#1fc865]" />
          <p className="flex items-center gap-2 text-sm text-[#7a807c]">
            <Loader2 className="size-4 animate-spin" />
            正在确认登录状态…
          </p>
        </div>
      </main>
    )
  }

  return (
    <Home
      account={account}
      loginOpen
      onLoginOpenChange={(open) => { if (!open) navigate('/', { replace: true }) }}
    />
  )
}
