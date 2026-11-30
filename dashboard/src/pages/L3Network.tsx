import { Link } from 'react-router-dom'
import { ArrowUpRight, Info, Network, Route, ShieldCheck, Terminal } from 'lucide-react'
import { Badge, Hint, Mono, Panel, useBrowserTitle } from '@/components/ui'
import { Alert, AlertDescription } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'

/**
 * L3 虚拟网卡组网说明。
 *
 * 这是 P2P 的可选形态：服务端下发网段与目录、两端建 TUN 网卡，让不认代理的应用也能按虚拟 IP
 * 或 `.ft` 域名直达。开关在服务端/客户端配置里，前端没有可代操作的入口，所以这里只讲清楚
 * 怎么配、需要什么权限、和普通 SOCKS5 模式的差别，避免把 L3 与普通 P2P 授权混为一谈。
 */
export function L3Network() {
  useBrowserTitle('L3 虚拟网卡组网 · FastTunnel')

  return <main className="mx-auto grid w-full max-w-5xl gap-6">
    <header className="grid gap-2">
      <div className="flex flex-wrap items-center gap-2">
        <h1 className="text-2xl font-semibold tracking-tight sm:text-3xl">L3 虚拟网卡组网</h1>
        <Badge tone="info">可选能力</Badge>
      </div>
      <p className="max-w-2xl text-sm text-muted-foreground">
        类似 Tailscale 的组网形态：服务端分配虚拟 IP 并下发成员目录，两台设备各建一块虚拟网卡，
        TCP/UDP 状态由两端内核负责。<code className="rounded bg-muted px-1 py-0.5 font-mono text-xs">ping</code>、
        <code className="rounded bg-muted px-1 py-0.5 font-mono text-xs">scp</code>、SMB 和任何不认代理的应用都能按虚拟 IP 直达。
      </p>
    </header>

    <Panel title="和 SOCKS5 出口有什么区别">
      <div className="grid gap-2 text-sm">
        <p className="text-muted-foreground"><strong className="text-foreground">普通 P2P（SOCKS5）</strong>：只影响把代理指向 <Mono>127.0.0.1:1080</Mono> 的应用，本机路由表不变，不需要管理员权限。</p>
        <p className="text-muted-foreground"><strong className="text-foreground">L3 虚拟网卡</strong>：在本机建网卡并接管组网流量，所有应用按虚拟 IP 直连，不用逐个配代理；代价是需要建网卡的权限。</p>
        <Hint>两者可以并存：只做 Web / TCP 穿透的部署保持 <Mono>EnableL3: false</Mono> 即可，打开 L3 不会影响其它 P2P 功能。</Hint>
      </div>
    </Panel>

    <Panel title="前置条件：默认隔离仍然生效">
      <Alert>
        <ShieldCheck />
        <AlertDescription>
          L3 不绕过 P2P 授权。入网设备默认互不相通，仍然要在节点管理台「P2P 授权」页给两台设备<strong className="text-foreground">双向</strong>放行全端口（<Mono>*</Mono> 或覆盖 1–65535），三层通道才会建成。只放行单个端口时，访客只能按 <Mono>提供端ID.ft:端口</Mono> 连那个服务，不会获得网卡级的全端口互通。
        </AlertDescription>
      </Alert>
      <Hint>设备仍需先用入网码兑换凭据（见 <Link className="underline underline-offset-4" to="/p2p">P2P 使用指南</Link>），L3 只是多一步网卡配置。</Hint>
    </Panel>

    <Panel title="开启 L3（两处开关都要开）">
      <ol className="grid gap-4">
        <li className="grid grid-cols-[2rem_minmax(0,1fr)] gap-x-3 border-b pb-4">
          <span aria-hidden className="flex size-8 items-center justify-center rounded-full border bg-muted font-mono text-sm font-semibold">1</span>
          <div className="grid min-w-0 gap-2">
            <h2 className="text-sm font-semibold">服务端开启组网目录</h2>
            <div className="grid min-w-0 gap-1 rounded-md border bg-muted/25 p-3 font-mono text-xs">
              <span>{'{'}</span>
              <span className="pl-4">{'"FastTunnel": {'}</span>
              <span className="pl-8">{'"P2PNetwork": { "Enabled": true, "Cidr": "100.64.0.0/16", "DirectorySeconds": 60 }'}</span>
              <span className="pl-4">{'}'}</span>
              <span>{'}'}</span>
            </div>
            <Hint><Mono>Enabled</Mono> 默认 <Mono>false</Mono>，未开启时目录接口直接 404，客户端即使配了 <Mono>EnableL3</Mono> 也只会反复重试。网段建议选 <Mono>100.64.0.0/10</Mono> 这类不与自己内网重叠的私有段；网络地址和广播地址不参与分配。</Hint>
          </div>
        </li>
        <li className="grid grid-cols-[2rem_minmax(0,1fr)] gap-x-3">
          <span aria-hidden className="flex size-8 items-center justify-center rounded-full border bg-muted font-mono text-sm font-semibold">2</span>
          <div className="grid min-w-0 gap-2">
            <h2 className="text-sm font-semibold">每台要进组的设备打开客户端开关</h2>
            <div className="grid min-w-0 gap-1 rounded-md border bg-muted/25 p-3 font-mono text-xs">
              <span>{'{'}</span>
              <span className="pl-4">{'"FastTunnel": {'}</span>
              <span className="pl-8">{'"P2P": { "EnableL3": true }'}</span>
              <span className="pl-4">{'}'}</span>
              <span>{'}'}</span>
            </div>
            <Hint><Mono>EnableL3</Mono> 默认 <Mono>false</Mono>：关闭时不建网卡、不需要管理员权限。凭据仍是入网码换来的 token，不需要另发一套密钥。</Hint>
          </div>
        </li>
      </ol>
    </Panel>

    <Panel title="网卡参数（可选）">
      <div className="grid gap-2 text-sm">
        <p className="text-muted-foreground"><Mono>L3Interface</Mono>：网卡名，Linux 默认 <Mono>ft0</Mono>、Windows 默认 <Mono>FastTunnel</Mono>；只允许字母、数字和 <Mono>- _ .</Mono>，最长 15 字符。</p>
        <p className="text-muted-foreground"><Mono>L3Mtu</Mono>：默认 <Mono>1400</Mono>，给直连封装留首部余量；超出 576–1500 会被收敛到边界。</p>
        <p className="text-muted-foreground"><Mono>L3Dns</Mono>：默认 <Mono>true</Mono>，本端占住虚拟地址的 53 端口应答 <Mono>.ft</Mono>，其余域名转给系统 DNS；设为 <Mono>false</Mono> 则不碰系统解析，仍可按虚拟 IP 全端口互通。</p>
      </div>
    </Panel>

    <Panel title="权限与依赖">
      <ul className="grid gap-2 text-sm text-muted-foreground">
        <li className="flex items-start gap-2"><Terminal className="mt-0.5 size-4 shrink-0" />Linux：需要能读写 <Mono>/dev/net/tun</Mono> 并有 <Mono>CAP_NET_ADMIN</Mono>（用 <Mono>sudo</Mono> 运行即可）。</li>
        <li className="flex items-start gap-2"><Terminal className="mt-0.5 size-4 shrink-0" />Windows：需要管理员权限，并把 <Mono>wintun.dll</Mono>（0.14 及以上）放到客户端同目录。</li>
        <li className="flex items-start gap-2"><Info className="mt-0.5 size-4 shrink-0" />缺权限或缺 DLL 时只留一条 warning，不会拖垮其它 P2P 功能；网卡没建起来时仍可退回 SOCKS5 用法。</li>
      </ul>
    </Panel>

    <Panel title="组网后怎么用">
      <div className="grid min-w-0 gap-2 rounded-md border bg-muted/25 p-3 font-mono text-xs">
        <span>ping 100.64.0.2</span>
        <span>ssh root@100.64.0.2</span>
        <span>smbclient //100.64.0.2/视频</span>
        <span className="text-muted-foreground"># 也可以用成员名</span>
        <span>ssh diskstation.ft</span>
      </div>
      <div className="grid gap-2 text-sm text-muted-foreground">
        <p><Mono>成员ID.ft</Mono> 直接解析到该成员的虚拟 IP；成员名为纯 ASCII 时也认（如 <Mono>diskstation.ft</Mono>）。目录外的名字回 NXDOMAIN，AAAA 回空答案让应用立刻改问 A。</p>
        <p>非 <Mono>.ft</Mono> 查询原样转给系统正在用的 DNS，正常上网不受影响。没有 systemd-resolved 的 Linux 发行版可能下发 DNS 失败，把 <Mono>100.64.0.1</Mono> 加进系统 DNS 即可用上域名，或直接按虚拟 IP 连接。</p>
        <p><Route className="mr-1 inline-block size-3.5 align-text-bottom" />每对成员只由编号较小的一侧开流；通道没就绪时直接丢包让内核重传，不为掉线设备积压。成员掉线不影响其余设备互通。</p>
        <p><Network className="mr-1 inline-block size-3.5 align-text-bottom" />服务端可以重新发放地址，客户端拿到新目录后自动重建网卡；要稳定标识请用 <Mono>.ft</Mono> 域名而不是 IP。建流时校验声明的虚拟 IP，之后每个包的源地址也必须与该通道成员一致。</p>
      </div>
      <div className="flex flex-wrap items-center gap-2">
        <Button variant="outline" size="sm" asChild><Link to="/p2p">返回 P2P 指南 <ArrowUpRight /></Link></Button>
        <Button variant="ghost" size="sm" asChild><Link to="/client">下载客户端</Link></Button>
      </div>
    </Panel>
  </main>
}
