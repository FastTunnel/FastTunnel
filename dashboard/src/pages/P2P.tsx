import { Link } from 'react-router-dom'
import { ArrowUpRight, Cable, Info, Network, ShieldCheck, Terminal } from 'lucide-react'
import { gatewayPreview } from '../api/gateway'
import { useAccount } from '../components/ControlAccount'
import { Badge, Hint, Mono, Panel, useBrowserTitle } from '../components/ui'
import { Alert, AlertDescription } from '../components/ui/alert'
import { Button } from '../components/ui/button'

/**
 * C 端 P2P 使用说明。
 *
 * 云门户当前提供的是公网域名/TCP 入口，P2P 的设备台账、入网码和授权仍在自托管节点管理台
 * （/admin 前缀，使用节点管理员账号）。这里先把完整使用路径讲清楚，并按工作空间能力开关
 * 显示开通状态；不伪造云侧尚未提供的签发/授权按钮，避免用户点进去碰壁。
 */
export function P2PGuide() {
  useBrowserTitle('P2P 使用指南 · FastTunnel')
  const { tenant } = useAccount()
  const enabled = gatewayPreview || (tenant?.p2pEnabled ?? false)

  return <main className="mx-auto grid w-full max-w-5xl gap-6">
    <header className="grid gap-2">
      <div className="flex flex-wrap items-center gap-2">
        <h1 className="text-2xl font-semibold tracking-tight sm:text-3xl">P2P 私网：让自己的设备互相访问</h1>
        <Badge tone={enabled ? 'ok' : 'warn'}>{enabled ? '已开通' : '未开通'}</Badge>
      </div>
      <p className="max-w-2xl text-sm text-muted-foreground">
        {tenant ? `${tenant.name} · ` : ''}公网隧道解决「把本机网站分享给外人」，P2P 解决「自己的两台设备互相连通」。
        入网设备默认隔离，只有显式授权后才可达；能 UDP 直连就直连，否则走加密中继，不占用公网域名和端口。
      </p>
      {gatewayPreview && <p className="text-xs text-muted-foreground">本地预览 · 开通状态为演示数据</p>}
    </header>

    {!enabled && (
      <Alert>
        <Info />
        <AlertDescription>
          当前工作空间尚未开通私网能力。开通后即可让笔记本、家里 NAS、办公室主机等设备组成私网；
          未开通时也可以先照着下面的流程了解需要准备什么。
        </AlertDescription>
      </Alert>
    )}

    <div className="grid gap-6 lg:grid-cols-2">
      <Panel title="什么时候用 P2P">
        <ul className="grid gap-2 text-sm text-muted-foreground">
          <li className="flex items-start gap-2"><Cable className="mt-0.5 size-4 shrink-0" />SSH、远程桌面、访问家里 NAS：只给自己的设备连，不暴露到公网。</li>
          <li className="flex items-start gap-2"><ShieldCheck className="mt-0.5 size-4 shrink-0" />默认隔离：没在授权页放行过的一对设备，即使都在线也连不通。</li>
          <li className="flex items-start gap-2"><Network className="mt-0.5 size-4 shrink-0" />全端口授权会打开 L3 组网，可用虚拟 IP 或 <Mono>成员ID.ft</Mono> 访问任意端口；两台设备要互访需双向放行。</li>
        </ul>
      </Panel>
      <Panel title="P2P 与公网入口的分工">
        <div className="grid gap-2 text-sm">
          <p className="text-muted-foreground"><strong className="text-foreground">公网域名 / TCP 地址</strong>：把本机服务发布到互联网，任何人拿到 URL 都能访问，用证书和准入闸门保护。</p>
          <p className="text-muted-foreground"><strong className="text-foreground">P2P 私网</strong>：设备之间的内部通道，不生成公网 URL，也不占用域名和 TCP 地址配额。</p>
          <p className="text-muted-foreground">私网里的服务如果要对外发布，仍需单独申请公网入口，两者不能互相替代。</p>
        </div>
      </Panel>
    </div>

    <Panel title="像局域网一样直达？用 L3 虚拟网卡" action={<Button variant="ghost" size="sm" asChild><Link to="/p2p/l3">查看 L3 指南 <ArrowUpRight /></Link></Button>}>
      <Hint>
        上面的用法只影响把代理指向 <Mono>127.0.0.1:1080</Mono> 的应用。若希望 <Mono>ping</Mono>、SSH、SMB 和任何不认代理的应用都按虚拟 IP 或 <Mono>.ft</Mono> 域名直达，可另外打开可选的 L3 组网：服务端下发网段与成员目录，两端各建一块虚拟网卡（Linux 需 <Mono>CAP_NET_ADMIN</Mono>，Windows 需管理员权限与 <Mono>wintun.dll</Mono>）。默认关闭，不影响现有 P2P 用法。
      </Hint>
    </Panel>

    <Panel title="四步开始使用">
      <ol className="grid gap-4">
        <li className="grid grid-cols-[2rem_minmax(0,1fr)] gap-x-3 border-b pb-4 last:border-b-0 last:pb-0">
          <span aria-hidden className="flex size-8 items-center justify-center rounded-full border bg-muted font-mono text-sm font-semibold">1</span>
          <div className="grid min-w-0 gap-2">
            <h2 className="text-sm font-semibold">签发一次性入网码</h2>
            <Hint>
              入网码在<strong>节点管理台「入网码」页</strong>签发（<Mono>/admin</Mono> 前缀，登录节点管理员账号），明文只显示一次，
              有效期默认 15 分钟且只能用一次。节点是你自己部署的，这一步就由你自己完成；节点是别人提供给你的，直接向对方索要一枚码。
            </Hint>
          </div>
        </li>
        <li className="grid grid-cols-[2rem_minmax(0,1fr)] gap-x-3 border-b pb-4 last:border-b-0 last:pb-0">
          <span aria-hidden className="flex size-8 items-center justify-center rounded-full border bg-muted font-mono text-sm font-semibold">2</span>
          <div className="grid min-w-0 gap-2">
            <h2 className="text-sm font-semibold">在设备上运行一条命令、粘贴一串码</h2>
            <div className="flex w-fit max-w-full items-center gap-2 rounded-md border bg-muted/25 px-3 py-2">
              <Terminal className="size-4 shrink-0 text-muted-foreground" />
              <Mono>FastTunnel.Client p2p-enroll</Mono>
            </div>
            <Hint>
              设备操作者只需要做这两步：运行上面的命令，把第 1 步得到的入网码粘贴后回车。
              入网码里已带上节点地址和证书指纹，<strong>不需要填任何地址、端口或指纹</strong>。
              成功后本地生成 <Mono>fasttunnel-peer.json</Mono>，以后直接启动客户端就会自动入网，不再需要复制配置。
            </Hint>
          </div>
        </li>
        <li className="grid grid-cols-[2rem_minmax(0,1fr)] gap-x-3 border-b pb-4 last:border-b-0 last:pb-0">
          <span aria-hidden className="flex size-8 items-center justify-center rounded-full border bg-muted font-mono text-sm font-semibold">3</span>
          <div className="grid min-w-0 gap-2">
            <h2 className="text-sm font-semibold">放行「提供端 ← 访客」</h2>
            <Hint>在节点管理台「P2P 授权」页选择提供端（被访问的设备）、访客（发起访问的设备）和端口。写 <Mono>*</Mono> 表示全部端口并开放 L3 组网；按端口放行时访客只能访问对应端口。</Hint>
          </div>
        </li>
        <li className="grid grid-cols-[2rem_minmax(0,1fr)] gap-x-3">
          <span aria-hidden className="flex size-8 items-center justify-center rounded-full border bg-muted font-mono text-sm font-semibold">4</span>
          <div className="grid min-w-0 gap-2">
            <h2 className="text-sm font-semibold">从访客设备发起访问</h2>
            <p className="text-sm text-muted-foreground">
              访客客户端运行后自带一个 SOCKS5 出口（默认 <Mono>127.0.0.1:1080</Mono>）。在访客设备上启动客户端，
              再把应用（浏览器、SSH 客户端、数据库工具等支持 SOCKS5 代理的软件）的代理指到这个地址，
              目标地址写 <Mono>提供端ID.ft:端口</Mono>。例如提供端叫 <Mono>home</Mono>，想连它的 SSH 就是 <Mono>home.ft:22</Mono>，
              想连远程桌面就是 <Mono>home.ft:3389</Mono>——客户端会按云端授权自动放行对应端口。
              开启了 L3 组网的设备更简单：直接 <Mono>ping</Mono> 或按 <Mono>成员ID.ft</Mono> 访问，任何应用都不用配代理。
            </p>
          </div>
        </li>
      </ol>
    </Panel>

    <Panel title="开始之前要知道">
      <div className="grid gap-2 text-sm text-muted-foreground">
        <p>设备台账、入网码和授权目前由自托管节点管理台维护（<Mono>/admin</Mono> 前缀，使用节点管理员账号，与云账号不同）。当前版本请在节点管理台完成第 1、3 步，本页负责把使用路径讲清楚。</p>
        <p>授权变更会自动下发到客户端：新增最长约 1 分钟生效，撤销最长约 15 秒生效，不需要重启客户端。撤销设备后，原有连接会按策略到期时间断开。</p>
      </div>
      <div className="flex flex-wrap items-center gap-2">
        <Button variant="outline" size="sm" asChild><Link to="/client">下载客户端 <ArrowUpRight /></Link></Button>
        <Button variant="ghost" size="sm" asChild><Link to="/">返回概览</Link></Button>
      </div>
    </Panel>
  </main>
}
