import { NavLink, useLocation } from 'react-router-dom'
import { Cable, Cloud, Download, Globe2, LayoutDashboard, Network, Route, ShieldCheck } from 'lucide-react'
import type { ReactNode } from 'react'
import { gatewayPreview } from '../api/gateway'
import { Toaster, PromptHost, useBrowserTitle } from './ui'
import { Badge } from './ui/badge'
import { Breadcrumb, BreadcrumbItem, BreadcrumbList, BreadcrumbPage } from './ui/breadcrumb'
import { Separator } from './ui/separator'
import { Sidebar, SidebarContent, SidebarFooter, SidebarGroup, SidebarGroupContent, SidebarGroupLabel, SidebarHeader, SidebarInset, SidebarMenu, SidebarMenuButton, SidebarMenuItem, SidebarProvider, SidebarRail, SidebarTrigger, useSidebar } from './ui/sidebar'

/**
 * C 端云门户外壳（根 path）：概览为门户首屏，域名/TCP 两页在「公网接入」下，账号与安全、客户端在「账户与帮助」下。
 *
 * 与节点管理台（components/Layout.tsx，/admin 前缀）是两套身份平面：
 * 这里只认控制面会话 Cookie，不做节点 /healthz 探活，也不显示版本号。
 * 外壳只在 components/ControlAccount.tsx 的 SessionGate 确认会话已建立之后才渲染，
 * 所以未登录／离线时用户看到的是一张裸登录卡，而不是带着侧栏和顶栏的半空页面。
 */

interface NavItem { to: string; label: string; icon: typeof Cloud }
const groups: { label: string; items: NavItem[] }[] = [
  { label: '门户', items: [{ to: '/', label: '概览', icon: LayoutDashboard }] },
  { label: '公网接入', items: [{ to: '/domains', label: '域名', icon: Globe2 }, { to: '/tcp-addresses', label: 'TCP 地址', icon: Cable }] },
  { label: '账户与帮助', items: [{ to: '/account', label: '账号与安全', icon: ShieldCheck }, { to: '/client', label: '客户端', icon: Download }, { to: '/p2p', label: 'P2P 使用指南', icon: Network }, { to: '/p2p/l3', label: 'L3 虚拟网卡组网', icon: Route }] },
]

// 概览独占根路径，其余按其路径段前缀匹配（详情页 /domains/:id 仍高亮「域名」）。
// /p2p/l3 有独立导航项，所以 /p2p 只精确匹配，避免两项同时高亮、面包屑指回父页。
function isActive(path: string, target: string) {
  if (target === '/') return path === '/'
  if (target === '/p2p') return path === target
  return path === target || path.startsWith(`${target}/`)
}

const allItems = groups.flatMap((group) => group.items)

function PortalSidebar({ path }: { path: string }) {
  const { setOpenMobile } = useSidebar()
  return (
    <Sidebar>
      <SidebarHeader>
        <SidebarMenu><SidebarMenuItem>
          <SidebarMenuButton size="lg" asChild>
            <NavLink to="/" onClick={() => setOpenMobile(false)}>
              <span className="flex aspect-square size-8 items-center justify-center rounded-lg bg-sidebar-primary text-sidebar-primary-foreground"><Cloud className="size-4" /></span>
              <span className="grid flex-1 text-left text-sm leading-tight"><span className="truncate font-semibold">FastTunnel</span><span className="truncate text-xs">云服务门户</span></span>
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
                  <SidebarMenuButton asChild isActive={isActive(path, to)}>
                    <NavLink to={to} onClick={() => setOpenMobile(false)}><Icon /><span>{label}</span></NavLink>
                  </SidebarMenuButton>
                </SidebarMenuItem>
              ))}
            </SidebarMenu></SidebarGroupContent>
          </SidebarGroup>
        ))}
      </SidebarContent>
      {gatewayPreview && (
        <SidebarFooter><div className="px-2 py-1"><Badge variant="outline">本地预览</Badge></div></SidebarFooter>
      )}
      <SidebarRail />
    </Sidebar>
  )
}

export function Portal({ children }: { children: ReactNode }) {
  const path = useLocation().pathname
  useBrowserTitle('FastTunnel 云服务门户')
  const current = allItems.find(({ to }) => isActive(path, to))

  return (
    <SidebarProvider defaultOpen={!document.cookie.split('; ').includes('sidebar_state=false')}>
      <PortalSidebar path={path} />
      <SidebarInset className="min-w-0">
        <header className="flex h-16 shrink-0 items-center gap-2 border-b border-border px-4">
          <SidebarTrigger className="-ml-1" aria-label="切换侧栏" />
          <Separator orientation="vertical" className="mr-2 data-[orientation=vertical]:h-4" />
          <Breadcrumb><BreadcrumbList>
            <BreadcrumbItem><BreadcrumbPage>{current?.label ?? '云服务门户'}</BreadcrumbPage></BreadcrumbItem>
          </BreadcrumbList></Breadcrumb>
        </header>
        <div className="mx-auto flex w-full max-w-7xl flex-1 flex-col gap-4 p-4 md:p-6">{children}</div>
      </SidebarInset>
      <Toaster />
      <PromptHost />
    </SidebarProvider>
  )
}
