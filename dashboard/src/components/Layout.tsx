import { useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { Activity, LayoutDashboard, ScrollText, Server, ShieldCheck, SlidersHorizontal, Ticket, Users, Waypoints } from 'lucide-react'
import type { ReactNode } from 'react'
import type { Health } from '../api/types'
import { healthz } from '../api/client'
import { authToken, setAuthToken } from '../api/client'
import { AppShell, PageTitle } from './AppShell'
import type { ShellNavItem } from './AppShell'
import { PromptHost, Toaster, toast, useBrowserTitle } from './ui'
import { Button } from './ui/button'

// 节点管理台专用外壳；C 端首页的外壳同源（components/AppShell.tsx），只是导航项与右侧动作不同。
const items: ShellNavItem[] = [
  { to: '/admin', label: '概览', icon: LayoutDashboard, hint: '服务运行状态', end: true },
  { to: '/admin/online', label: '在线客户端', icon: Users, hint: '登录在线的设备与其服务' },
  { to: '/admin/peers', label: '设备台账', icon: Server, hint: '已入网设备与吊销' },
  { to: '/admin/grants', label: 'P2P 授权', icon: ShieldCheck, hint: '设备之间的访问授权' },
  { to: '/admin/tickets', label: '入网码', icon: Ticket, hint: '签发与作废' },
  { to: '/admin/tunnels', label: '隧道映射', icon: Waypoints, hint: '域名与端口转发' },
  { to: '/admin/access', label: '接入配置', icon: SlidersHorizontal, hint: '白名单与限流' },
  { to: '/admin/traffic', label: '流量', icon: Activity, hint: '实时吞吐与累计' },
  { to: '/admin/audit', label: '审计日志', icon: ScrollText, hint: '操作与封禁记录' },
]

export function Layout({ children }: { children: ReactNode }) {
  useBrowserTitle('FastTunnel 节点管理台')
  const navigate = useNavigate()
  const [health, setHealth] = useState<Health | null>(null)

  useEffect(() => {
    let alive = true
    const tick = () =>
      healthz()
        .then((value) => alive && setHealth(value as Health))
        .catch(() => alive && setHealth(null))
    tick()
    const timer = setInterval(tick, 15000)
    return () => {
      alive = false
      clearInterval(timer)
    }
  }, [])

  function logout() {
    setAuthToken('')
    toast('已退出登录')
    navigate('/admin/login')
  }

  return (
    <>
      <AppShell
        brand={{ name: 'FastTunnel', suffix: '节点管理台', home: '/admin' }}
        items={items}
        actions={
          <>
            <span className="hidden items-center gap-2 rounded-full bg-muted px-3 py-1.5 text-xs text-foreground/75 sm:inline-flex">
              <span className={`size-1.5 rounded-full ${health ? 'bg-brand' : 'bg-destructive'}`} aria-hidden />
              {health ? '服务在线' : '连接中断'}
              {health?.version && <span className="text-subtle">v{health.version}</span>}
            </span>
            {authToken() && (
              <Button variant="ghost" size="sm" onClick={logout}>
                退出
              </Button>
            )}
          </>
        }
      >
        {children}
      </AppShell>
      <Toaster />
      <PromptHost />
    </>
  )
}

export { PageTitle }