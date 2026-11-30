import { NavLink, useLocation, useNavigate } from 'react-router-dom'
import { useTheme } from 'next-themes'
import { useLayoutEffect, useRef } from 'react'
import { CircleUserRound, Cloud, Globe2, LayoutDashboard, LogOut, Moon, Rocket, Router, ShieldCheck, Sun } from 'lucide-react'
import { BrandMark } from '@/components/BrandMark'
import { useAccount } from './ControlAccount'
import type { CSSProperties, ReactNode } from 'react'
import { gatewayPreview } from '../api/gateway'
import { Toaster, PromptHost, toast, useBrowserTitle } from './ui'
import { Badge } from './ui/badge'
import { Breadcrumb, BreadcrumbItem, BreadcrumbList, BreadcrumbPage } from './ui/breadcrumb'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuLabel, DropdownMenuRadioGroup, DropdownMenuRadioItem, DropdownMenuSeparator, DropdownMenuSub, DropdownMenuSubContent, DropdownMenuSubTrigger, DropdownMenuTrigger } from './ui/dropdown-menu'
import { Sidebar, SidebarContent, SidebarFooter, SidebarGroup, SidebarGroupContent, SidebarGroupLabel, SidebarHeader, SidebarInset, SidebarMenu, SidebarMenuButton, SidebarMenuItem, SidebarProvider, SidebarTrigger, useSidebar } from './ui/sidebar'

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
  { label: '门户', items: [{ to: '/', label: '概览', icon: LayoutDashboard }, { to: '/client', label: '快速上手', icon: Rocket }] },
  { label: '公网接入', items: [{ to: '/domains', label: '域名', icon: Globe2 }, { to: '/tcp-addresses', label: 'TCP 地址', icon: Router }] },
]
const accountItem = { to: '/account', label: '账号与安全', icon: ShieldCheck }

const roleLabel = { owner: '所有者', admin: '管理员', member: '成员' } as const
const sidebarLabel = 'transition-opacity duration-150 group-data-[collapsible=icon]:opacity-0 motion-reduce:transition-none'
const sidebarBadgeButton = 'h-11 rounded-xl px-0.5 transition-colors group-data-[collapsible=icon]:h-11! group-data-[collapsible=icon]:w-full! group-data-[collapsible=icon]:px-0.5!'

function AccountChip() {
  const navigate = useNavigate()
  const { setOpenMobile } = useSidebar()
  const { setTheme, theme = 'system' } = useTheme()
  const { me, tenant, selectTenant, signOut } = useAccount()
  const workspaces = me?.workspaces ?? []
  const workspaceName = tenant?.name ?? (gatewayPreview ? '本地预览' : '未选择工作空间')

  function logout() {
    toast('已退出登录')
    // signOut 会把会话层置为未登录，SessionGate 随之换成登录卡；先用 toast 留一句反馈，
    // 因为门户外壳（含 Toaster）会因为退出而卸载。
    void signOut()
  }

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <SidebarMenuButton size="lg" className={`${sidebarBadgeButton} data-[state=open]:bg-sidebar-accent`} aria-label="账号菜单">
          <span className="flex size-8 shrink-0 items-center justify-center rounded-lg bg-indigo-600 text-sm font-semibold text-white dark:bg-indigo-400 dark:text-indigo-950" aria-hidden>{workspaceName.slice(0, 1)}</span>
          <span className={`grid min-w-0 flex-1 text-left leading-tight ${sidebarLabel}`}>
            <span className="truncate text-sm font-medium">{workspaceName}</span>
            {tenant && <span className="truncate text-[11px] text-muted-foreground">{roleLabel[tenant.role]}</span>}
          </span>
          <CircleUserRound className={`ml-auto mr-2 text-muted-foreground ${sidebarLabel}`} />
        </SidebarMenuButton>
      </DropdownMenuTrigger>
      <DropdownMenuContent side="top" align="start" sideOffset={8} className="w-60 rounded-xl p-1.5 shadow-lg [&_[role=menuitem]]:min-h-9">
        <DropdownMenuLabel className="text-xs text-muted-foreground">{workspaceName}</DropdownMenuLabel>
        <DropdownMenuItem onSelect={() => { setOpenMobile(false); navigate('/account') }}><ShieldCheck />账号与安全</DropdownMenuItem>
        {workspaces.length > 1 && (
          <DropdownMenuSub>
            <DropdownMenuSubTrigger><Cloud />切换工作空间</DropdownMenuSubTrigger>
            <DropdownMenuSubContent>
              <DropdownMenuRadioGroup value={tenant?.id ?? ''} onValueChange={(id) => { if (id !== tenant?.id) { selectTenant(id); toast(`已切换到「${workspaces.find((item) => item.id === id)?.name ?? id}」`) } }}>
                {workspaces.map((item) => <DropdownMenuRadioItem key={item.id} value={item.id}>{item.name} · {roleLabel[item.role]}</DropdownMenuRadioItem>)}
              </DropdownMenuRadioGroup>
            </DropdownMenuSubContent>
          </DropdownMenuSub>
        )}
        <DropdownMenuSeparator />
        <DropdownMenuSub>
          <DropdownMenuSubTrigger><Sun />主题</DropdownMenuSubTrigger>
          <DropdownMenuSubContent>
            <DropdownMenuRadioGroup value={theme} onValueChange={setTheme}>
              <DropdownMenuRadioItem value="light">亮色</DropdownMenuRadioItem>
              <DropdownMenuRadioItem value="dark"><Moon />暗色</DropdownMenuRadioItem>
              <DropdownMenuRadioItem value="system">跟随系统</DropdownMenuRadioItem>
            </DropdownMenuRadioGroup>
          </DropdownMenuSubContent>
        </DropdownMenuSub>
        <DropdownMenuSeparator />
        <DropdownMenuItem variant="destructive" onSelect={() => void logout()}><LogOut />退出登录</DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}

// 概览独占根路径，其余按其路径段前缀匹配（详情页 /domains/:id 仍高亮「域名」）。
function isActive(path: string, target: string) {
  if (target === '/') return path === '/'
  return path === target || path.startsWith(`${target}/`)
}

const allItems = [...groups.flatMap((group) => group.items), accountItem]
const portalSidebarCookie = 'fasttunnel_portal_sidebar'

function PortalSidebar({ path }: { path: string }) {
  const { setOpenMobile } = useSidebar()
  function renderItem({ to, label, icon: Icon }: NavItem) {
    return (
      <SidebarMenuItem key={to}>
        <SidebarMenuButton asChild isActive={isActive(path, to)} tooltip={label} className="h-9 rounded-lg px-2.5 text-sidebar-foreground/80 transition-colors group-data-[collapsible=icon]:h-9! group-data-[collapsible=icon]:w-full! group-data-[collapsible=icon]:px-2.5! data-[active=true]:bg-indigo-100 data-[active=true]:text-indigo-800 dark:data-[active=true]:bg-indigo-950 dark:data-[active=true]:text-indigo-200">
          <NavLink to={to} end={to === '/'} aria-label={label} onClick={() => setOpenMobile(false)}>
            <Icon /><span className={sidebarLabel}>{label}</span>
          </NavLink>
        </SidebarMenuButton>
      </SidebarMenuItem>
    )
  }
  return (
    <Sidebar variant="inset" collapsible="icon" className="ease-in-out motion-reduce:transition-none">
      <SidebarHeader className="px-2 pt-3 pb-5">
        <SidebarMenu><SidebarMenuItem>
          <SidebarMenuButton size="lg" asChild tooltip="FastTunnel" className={`${sidebarBadgeButton} gap-2.5`}>
            <NavLink to="/" end aria-label="FastTunnel 概览" onClick={() => setOpenMobile(false)}>
              <span className="grid size-8 shrink-0 place-items-center rounded-lg bg-indigo-100 text-indigo-700 dark:bg-indigo-950 dark:text-indigo-200"><BrandMark className="size-5 fill-current" /></span>
              <span className={`truncate text-base font-semibold ${sidebarLabel}`}>FastTunnel</span>
            </NavLink>
          </SidebarMenuButton>
        </SidebarMenuItem></SidebarMenu>
      </SidebarHeader>
      <SidebarContent role="navigation" aria-label="门户导航" className="gap-4 px-2 group-data-[collapsible=icon]:overflow-y-auto group-data-[collapsible=icon]:[scrollbar-width:none]">
        {groups.map((group) => (
          <SidebarGroup key={group.label} className="p-0">
            <SidebarGroupLabel className={`h-6 px-2.5 text-xs text-muted-foreground group-data-[collapsible=icon]:mt-0 ${sidebarLabel}`}>{group.label}</SidebarGroupLabel>
            <SidebarGroupContent><SidebarMenu>{group.items.map(renderItem)}</SidebarMenu></SidebarGroupContent>
          </SidebarGroup>
        ))}
        <SidebarMenu className="mt-auto">{renderItem(accountItem)}</SidebarMenu>
      </SidebarContent>
      <SidebarFooter className="mx-2 mt-3 border-t border-sidebar-border px-0 pt-2 pb-1">
        <SidebarMenu><SidebarMenuItem><AccountChip /></SidebarMenuItem></SidebarMenu>
      </SidebarFooter>
    </Sidebar>
  )
}

export function Portal({ children }: { children: ReactNode }) {
  const path = useLocation().pathname
  const scrollRegion = useRef<HTMLDivElement>(null)
  useBrowserTitle('FastTunnel')
  const current = allItems.find(({ to }) => isActive(path, to))

  useLayoutEffect(() => {
    if (scrollRegion.current) scrollRegion.current.scrollTop = 0
  }, [path])

  return (
    <SidebarProvider cookieName={portalSidebarCookie} defaultOpen={!document.cookie.split('; ').includes(`${portalSidebarCookie}=false`)} style={{ '--sidebar-width': '13.5rem', '--sidebar-width-icon': '3.25rem' } as CSSProperties} className="h-dvh min-h-0 overflow-hidden bg-sidebar [&_[data-slot=sidebar-gap]]:ease-in-out motion-reduce:[&_[data-slot=sidebar-gap]]:transition-none">
      <PortalSidebar path={path} />
      <SidebarInset className="min-w-0 overflow-hidden md:border md:border-border md:peer-data-[variant=inset]:shadow-xs md:peer-data-[variant=inset]:peer-data-[state=collapsed]:ml-0 [&_[data-slot=card]]:shadow-xs">
        <header className="flex h-14 shrink-0 items-center gap-2 border-b border-border px-4 lg:px-5">
          <SidebarTrigger className="-ml-1 size-8 text-muted-foreground" aria-label="切换侧栏" />
          <Breadcrumb><BreadcrumbList className="gap-2">
            <BreadcrumbItem><BreadcrumbPage>{current?.label ?? 'FastTunnel'}</BreadcrumbPage></BreadcrumbItem>
            {gatewayPreview && <BreadcrumbItem><Badge variant="outline" title="变更仅保存在当前浏览器">本地预览</Badge></BreadcrumbItem>}
          </BreadcrumbList></Breadcrumb>
        </header>
        <div ref={scrollRegion} className="min-h-0 flex-1 overflow-y-auto overscroll-y-contain">
          <div className="mx-auto flex min-h-full w-full max-w-[92rem] flex-col gap-4 px-4 py-6 sm:px-6 lg:px-10 lg:py-8 xl:px-14">{children}</div>
        </div>
      </SidebarInset>
      <Toaster />
      <PromptHost />
    </SidebarProvider>
  )
}
