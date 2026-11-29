import { NavLink, useLocation, useNavigate } from 'react-router-dom'
import { Activity, Cable, Globe2, KeyRound, LayoutDashboard, ListChecks, Monitor, Network, RadioTower, Settings, Waypoints } from 'lucide-react'
import { useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import { authToken, setAuthToken } from '../api/client'
import { healthz } from '../api/client'
import type { Health } from '../api/types'
import { Toaster, PromptHost, toast } from './ui'
import { Badge } from './ui/badge'
import { Breadcrumb, BreadcrumbItem, BreadcrumbList, BreadcrumbPage, BreadcrumbSeparator } from './ui/breadcrumb'
import { Button } from './ui/button'
import { Separator } from './ui/separator'
import { Sidebar, SidebarContent, SidebarFooter, SidebarGroup, SidebarGroupContent, SidebarGroupLabel, SidebarHeader, SidebarInset, SidebarMenu, SidebarMenuButton, SidebarMenuItem, SidebarProvider, SidebarRail, SidebarTrigger, useSidebar } from './ui/sidebar'

const groups = [
  { label: '公网网关', items: [
    { to: '/gateway/domains', label: '域名', icon: Globe2 },
    { to: '/gateway/tcp-addresses', label: 'TCP 地址', icon: Cable },
  ] },
  { label: '节点管理', items: [
    { to: '/', label: '概览', icon: LayoutDashboard },
    { to: '/peers', label: '设备台账', icon: Monitor },
    { to: '/grants', label: 'P2P 授权', icon: Network },
    { to: '/tickets', label: '入网码', icon: KeyRound },
    { to: '/tunnels', label: '隧道映射', icon: Waypoints },
    { to: '/access', label: '接入配置', icon: Settings },
    { to: '/traffic', label: '流量', icon: Activity },
    { to: '/audit', label: '审计日志', icon: ListChecks },
  ] },
]

function activePath(path: string, target: string) {
  return path === target || target !== '/' && path.startsWith(`${target}/`)
}

function AppSidebar({ path, preview, health, cloud }: { path: string; preview: boolean; health: Health | null; cloud: boolean }) {
  const { setOpenMobile } = useSidebar()
  return (
    <Sidebar>
      <SidebarHeader>
        <SidebarMenu><SidebarMenuItem>
          <SidebarMenuButton size="lg" asChild>
            <NavLink to={preview ? '/gateway/domains' : '/'} onClick={() => setOpenMobile(false)}>
              <span className="flex aspect-square size-8 items-center justify-center rounded-lg bg-sidebar-primary text-sidebar-primary-foreground"><RadioTower className="size-4" /></span>
              <span className="grid flex-1 text-left text-sm leading-tight"><span className="truncate font-semibold">FastTunnel</span><span className="truncate text-xs">服务端管理台</span></span>
            </NavLink>
          </SidebarMenuButton>
        </SidebarMenuItem></SidebarMenu>
      </SidebarHeader>
      <SidebarContent>
        {groups.slice(0, preview && !authToken() ? 1 : groups.length).map((group) => (
          <SidebarGroup key={group.label}>
            <SidebarGroupLabel>{group.label}</SidebarGroupLabel>
            <SidebarGroupContent><SidebarMenu>
              {group.items.map(({ to, label, icon: Icon }) => (
                <SidebarMenuItem key={to}>
                  <SidebarMenuButton asChild isActive={activePath(path, to)}>
                    <NavLink to={to} end={to === '/'} onClick={() => setOpenMobile(false)}><Icon /><span>{label}</span></NavLink>
                  </SidebarMenuButton>
                </SidebarMenuItem>
              ))}
            </SidebarMenu></SidebarGroupContent>
          </SidebarGroup>
        ))}
      </SidebarContent>
      <SidebarFooter><div className="flex items-center gap-2 px-2 py-1">
        <Badge variant="outline">{preview ? '本地预览' : health ? '服务在线' : cloud ? '云控制面' : '连接中断'}</Badge>
        {health?.version && <span className="text-xs text-muted-foreground">v{health.version}</span>}
      </div></SidebarFooter>
      <SidebarRail />
    </Sidebar>
  )
}

export function Layout({ children, preview = false }: { children: ReactNode; preview?: boolean }) {
  const navigate = useNavigate()
  const path = useLocation().pathname
  const gateway = path.startsWith('/gateway/')
  const [health, setHealth] = useState<Health | null>(null)
  const group = groups.find(({ items }) => items.some(({ to }) => activePath(path, to)))
  const current = group?.items.find(({ to }) => activePath(path, to))

  useEffect(() => {
    // 网关两页由云控制面承接，自托管的 /healthz 不在这里探活，否则每 15 秒白吃一个 502。
    if (preview || gateway) return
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
  }, [preview, gateway])

  function logout() {
    setAuthToken('')
    toast('已退出登录')
    navigate('/login')
  }

  return (
    <SidebarProvider defaultOpen={!document.cookie.split('; ').includes('sidebar_state=false')}>
      <AppSidebar path={path} preview={preview} health={health} cloud={gateway} />
      <SidebarInset className="min-w-0">
        <header className="flex h-16 shrink-0 items-center gap-2 border-b border-border px-4">
          <SidebarTrigger className="-ml-1" aria-label="切换侧栏" />
          <Separator orientation="vertical" className="mr-2 data-[orientation=vertical]:h-4" />
          <Breadcrumb><BreadcrumbList>
            <BreadcrumbItem className="hidden md:block">{group?.label}</BreadcrumbItem>
            <BreadcrumbSeparator className="hidden md:block" />
            <BreadcrumbItem><BreadcrumbPage>{current?.label}</BreadcrumbPage></BreadcrumbItem>
          </BreadcrumbList></Breadcrumb>
          <div className="ml-auto flex items-center gap-4 text-sm">
            {health && <div className="hidden gap-4 text-muted-foreground lg:flex">
              <span>在线客户端 {health.clientsOnline}</span><span>活动连接 {health.activeConnections}</span><span>站点 {health.webMappings} · 端口 {health.forwardMappings}</span>
            </div>}
            {authToken() && <Button variant="ghost" onClick={logout}>退出</Button>}
          </div>
        </header>
        <div className="mx-auto flex w-full max-w-7xl flex-1 flex-col gap-4 p-4 md:p-6">{children}</div>
      </SidebarInset>
      <Toaster />
      <PromptHost />
    </SidebarProvider>
  )
}

export function PageTitle({ title, desc, action }: { title: string; desc?: string; action?: ReactNode }) {
  return (
    <div className="flex flex-wrap items-start justify-between gap-4">
      <div className="min-w-0 space-y-1">
        <h1 className="break-anywhere text-2xl font-semibold tracking-tight md:text-3xl">{title}</h1>
        {desc && <p className="max-w-3xl text-sm text-muted-foreground">{desc}</p>}
      </div>
      {action && <div className="flex shrink-0 flex-wrap items-center gap-2">{action}</div>}
    </div>
  )
}
