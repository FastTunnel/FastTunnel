import { NavLink, useLocation, useNavigate } from 'react-router-dom'
import { Activity, KeyRound, LayoutDashboard, ListChecks, Monitor, Network, RadioTower, Settings, Waypoints } from 'lucide-react'
import { useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import { authToken, setAuthToken } from '../api/client'
import { healthz } from '../api/client'
import type { Health } from '../api/types'
import { Toaster, PromptHost, toast, useBrowserTitle } from './ui'
import { Badge } from './ui/badge'
import { Breadcrumb, BreadcrumbItem, BreadcrumbList, BreadcrumbPage, BreadcrumbSeparator } from './ui/breadcrumb'
import { Button } from './ui/button'
import { Separator } from './ui/separator'
import { Sidebar, SidebarContent, SidebarFooter, SidebarGroup, SidebarGroupContent, SidebarGroupLabel, SidebarHeader, SidebarInset, SidebarMenu, SidebarMenuButton, SidebarMenuItem, SidebarProvider, SidebarRail, SidebarTrigger, useSidebar } from './ui/sidebar'

// 节点管理台专用外壳；C 端云门户的外壳在 components/PortalLayout.tsx，两套身份平面不再混排。
const groups = [
  { label: '节点管理', items: [
    { to: '/admin', label: '概览', icon: LayoutDashboard },
    { to: '/admin/peers', label: '设备台账', icon: Monitor },
    { to: '/admin/grants', label: 'P2P 授权', icon: Network },
    { to: '/admin/tickets', label: '入网码', icon: KeyRound },
    { to: '/admin/tunnels', label: '隧道映射', icon: Waypoints },
    { to: '/admin/access', label: '接入配置', icon: Settings },
    { to: '/admin/traffic', label: '流量', icon: Activity },
    { to: '/admin/audit', label: '审计日志', icon: ListChecks },
  ] },
]

// 节点页没有更深一层的子路由，精确匹配即可；前缀匹配会让 /admin/peers 也把「概览」点亮
function activePath(path: string, target: string) {
  return path === target
}

function AppSidebar({ path, health }: { path: string; health: Health | null }) {
  const { setOpenMobile } = useSidebar()
  return (
    <Sidebar>
      <SidebarHeader>
        <SidebarMenu><SidebarMenuItem>
          <SidebarMenuButton size="lg" asChild>
            <NavLink to="/admin" onClick={() => setOpenMobile(false)}>
              <span className="flex aspect-square size-8 items-center justify-center rounded-lg bg-sidebar-primary text-sidebar-primary-foreground"><RadioTower className="size-4" /></span>
              <span className="grid flex-1 text-left text-sm leading-tight"><span className="truncate font-semibold">FastTunnel</span><span className="truncate text-xs">节点管理台</span></span>
            </NavLink>
          </SidebarMenuButton>
        </SidebarMenuItem></SidebarMenu>
      </SidebarHeader>
      <SidebarContent>
        {groups.map((group) => (
          <SidebarGroup key={group.label}>
            <SidebarGroupLabel>{group.label}</SidebarGroupLabel>
            <SidebarGroupContent><SidebarMenu>
              {group.items.map(({ to, label, icon: Icon }) => (
                <SidebarMenuItem key={to}>
                  <SidebarMenuButton asChild isActive={activePath(path, to)}>
                    <NavLink to={to} onClick={() => setOpenMobile(false)}><Icon /><span>{label}</span></NavLink>
                  </SidebarMenuButton>
                </SidebarMenuItem>
              ))}
            </SidebarMenu></SidebarGroupContent>
          </SidebarGroup>
        ))}
      </SidebarContent>
      <SidebarFooter><div className="flex items-center gap-2 px-2 py-1">
        <Badge variant="outline">{health ? '服务在线' : '连接中断'}</Badge>
        {health?.version && <span className="text-xs text-muted-foreground">v{health.version}</span>}
      </div></SidebarFooter>
      <SidebarRail />
    </Sidebar>
  )
}

export function Layout({ children }: { children: ReactNode }) {
  useBrowserTitle('FastTunnel 节点管理台')
  const navigate = useNavigate()
  const path = useLocation().pathname
  const [health, setHealth] = useState<Health | null>(null)
  const group = groups.find(({ items }) => items.some(({ to }) => activePath(path, to)))
  const current = group?.items.find(({ to }) => activePath(path, to))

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
    <SidebarProvider defaultOpen={!document.cookie.split('; ').includes('sidebar_state=false')}>
      <AppSidebar path={path} health={health} />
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
