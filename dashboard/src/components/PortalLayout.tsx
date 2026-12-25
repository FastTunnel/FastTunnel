import { useNavigate } from 'react-router-dom'
import { ChevronDown, CircleUserRound, Cloud, Globe2, LayoutDashboard, LogOut, MonitorSmartphone, Rocket, Router } from 'lucide-react'
import { AppShell, PageTitle } from './AppShell'
import type { ShellNavItem } from './AppShell'
import { useAccount } from './ControlAccount'
import { gatewayPreview } from '../api/gateway'
import { PromptHost, Toaster, toast, useBrowserTitle } from './ui'
import { Badge } from './ui/badge'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuLabel, DropdownMenuRadioGroup, DropdownMenuRadioItem, DropdownMenuSeparator, DropdownMenuSub, DropdownMenuSubContent, DropdownMenuSubTrigger, DropdownMenuTrigger } from './ui/dropdown-menu'

/**
 * 控制台外壳（/console 起头）：「概览」「快速上手」在前，公网接入的「域名」「TCP 地址」在后；
 * 账号与安全不单列在导航里，走右上角账号头像的弹层入口。
 *
 * 与节点管理台（components/Layout.tsx，/admin 前缀）共用 components/AppShell.tsx 的顶栏与侧栏，
 * 这里只负责控制台自己的导航项、右上角账号菜单，以及控制面会话之外不做节点探活这件事。
 */

const items: ShellNavItem[] = [
  { to: '/console', label: '概览', icon: LayoutDashboard, hint: '控制台总览', end: true },
  { to: '/client', label: '快速上手', icon: Rocket, hint: '客户端接入指引' },
  { to: '/devices', label: '客户端管理', icon: MonitorSmartphone, hint: '已登录的客户端设备' },
  { to: '/domains', label: '域名', icon: Globe2, hint: '公网域名接入' },
  { to: '/tcp-addresses', label: 'TCP 地址', icon: Router, hint: '公网端口映射' },
]

const roleLabel = { owner: '所有者', admin: '管理员', member: '成员' } as const

function AccountMenu() {
  const navigate = useNavigate()
  const { me, tenant, selectTenant, signOut } = useAccount()
  const workspaces = me?.workspaces ?? []
  const workspaceName = tenant?.name ?? (gatewayPreview ? '本地预览' : '未选择工作空间')

  function logout() {
    toast('已退出登录')
    // 先回官网再清会话：两步在同一事件里批处理，地址栏不会停在控制台深链上。
    // 退出后官网重新查 /auth/me 时会等注销请求落定（见 controlAuth.me），不会闪回已登录态。
    navigate('/', { replace: true })
    void signOut()
  }

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <button
          type="button"
          aria-label="账号菜单"
          className="flex h-9 items-center gap-2 rounded-full pl-0.5 pr-2 text-sm text-foreground transition-colors hover:bg-muted data-[state=open]:bg-muted"
        >
          <span className="grid size-7 shrink-0 place-items-center rounded-full bg-primary-soft text-[13px] font-semibold text-primary-soft-foreground" aria-hidden>
            {workspaceName.slice(0, 1)}
          </span>
          <span className="hidden max-w-[140px] truncate sm:block">{workspaceName}</span>
          <ChevronDown className="size-4 shrink-0 text-subtle" />
        </button>
      </DropdownMenuTrigger>
      <DropdownMenuContent side="bottom" align="end" sideOffset={8} className="w-60 rounded-xl p-1.5 [&_[role=menuitem]]:min-h-9">
        <DropdownMenuLabel className="text-xs text-muted-foreground">
          {workspaceName}
          {tenant && ` · ${roleLabel[tenant.role]}`}
        </DropdownMenuLabel>
        <DropdownMenuItem onSelect={() => navigate('/account')}><CircleUserRound />账号与安全</DropdownMenuItem>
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
        <DropdownMenuItem variant="destructive" onSelect={() => void logout()}><LogOut />退出登录</DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}

export function Portal({ children }: { children: React.ReactNode }) {
  useBrowserTitle('FastTunnel')

  return (
    <>
      <AppShell
        brand={{ name: 'FastTunnel', home: '/console' }}
        items={items}
        actions={
          <>
            {gatewayPreview && <Badge variant="outline" title="变更仅保存在当前浏览器">本地预览</Badge>}
            <AccountMenu />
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