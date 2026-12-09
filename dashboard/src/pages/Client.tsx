import { useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import { Link, Navigate, useSearchParams } from 'react-router-dom'
import { ArrowDownToLine, ArrowRight, ArrowUpRight, Check, Globe, Monitor, Network, Route, Router } from 'lucide-react'
import { gatewayApi, gatewayPreview, tunnelAccess } from '../api/gateway'
import type { DomainRow } from '../api/gateway'
import { useAccount } from '../components/ControlAccount'
import { PageTitle } from '../components/AppShell'
import { CopyValue } from '../components/CopyValue'
import { useBrowserTitle } from '../components/ui'
import { Alert, AlertDescription } from '../components/ui/alert'
import { Button } from '../components/ui/button'
import { Input } from '../components/ui/input'
import { Label } from '../components/ui/label'
import { previewApi } from './GatewayPreview'

const releases = 'https://github.com/FastTunnel/FastTunnel/releases'
const latestReleaseApi = 'https://api.github.com/repos/FastTunnel/FastTunnel/releases/latest'
type DownloadRelease = { tag_name: string; assets: { name: string }[] }

function releaseDownload(release: DownloadRelease | null, product: 'CLI' | 'Desktop', asset: string, legacy: readonly string[] = []) {
  if (!release) return releases + '/latest'

  const version = 'v' + release.tag_name.replace(/^v/i, '').replaceAll('+', '_')
  const candidates = [`FastTunnel-${product}-${version}-${asset}`, `FastTunnel-${product}-${asset}`, ...legacy]
  const name = candidates.find(candidate => release.assets.some(item => item.name === candidate))
  const tag = encodeURIComponent(release.tag_name)
  return name ? `${releases}/download/${tag}/${encodeURIComponent(name)}` : `${releases}/tag/${tag}`
}
const platforms = {
  windows: {
    os: 'windows', label: 'Windows x64', asset: 'NativeAOT-windows-x64.zip', legacy: ['ftc-win-x64.zip'], command: '.\\ftc.exe',
    hint: '解压后，在包含 ftc.exe、ftc.ini 和 wintun.dll 的文件夹里打开 PowerShell。',
  },
  linux: {
    os: 'linux', label: 'Linux x64', asset: 'NativeAOT-linux-x64.tar.gz', legacy: ['ftc-linux-x64.tar.gz'], command: './ftc',
    hint: '解压后，用终端进入包含 ftc 的文件夹。',
  },
  mac: {
    os: 'mac', label: 'macOS（Apple 芯片）', asset: 'NativeAOT-macos-arm64.tar.gz', legacy: ['ftc-osx-arm64.tar.gz'], command: './ftc',
    hint: '解压后，用终端进入包含 ftc 的文件夹。',
  },
  macIntel: {
    os: 'mac', label: 'macOS（Intel 芯片）', asset: 'NativeAOT-macos-x64.tar.gz', legacy: [], command: './ftc',
    hint: '解压后，用终端进入包含 ftc 的文件夹。',
  },
} as const
type Platform = keyof typeof platforms
type ClientOs = (typeof platforms)[Platform]['os']
type Scenario = 'web' | 'forward' | 'p2p' | 'l3'
type Protocol = 'tcp' | 'udp'

const scenarios = [
  { id: 'web', title: '发布 Web', description: '把本机网站分享成一个公网 HTTPS 链接。', icon: Globe },
  { id: 'forward', title: '公网端口转发', description: '从公网地址访问本机 TCP 或 UDP 服务。', icon: Router },
  { id: 'p2p', title: 'P2P 端口直连', description: '同账号设备共享指定 TCP 端口并发起打洞。', icon: Network },
  { id: 'l3', title: 'L3 虚拟网卡组网', description: '同账号设备通过虚拟 IP 访问彼此。', icon: Route },
] as const

function detectPlatform(): Platform | '' {
  const agent = navigator.userAgent
  if (/Android|iPhone|iPad|Macintosh/i.test(agent)) return ''
  if (/Windows/i.test(agent)) return 'windows'
  return /Linux/i.test(agent) ? 'linux' : ''
}

function Step({ number, title, children }: { number: number; title: string; children: ReactNode }) {
  return <section className="grid grid-cols-[2rem_minmax(0,1fr)] gap-x-3 border-b px-4 py-5 last:border-b-0 sm:gap-x-4 sm:px-6">
    <span aria-hidden className="flex size-8 items-center justify-center rounded-full border bg-muted font-mono text-sm font-semibold">{number}</span>
    <div className="grid min-w-0 content-start gap-3">
      <h2 className="min-h-8 content-center font-semibold">{title}</h2>
      {children}
    </div>
  </section>
}

export function ClientCenter() {
  useBrowserTitle('快速上手 · FastTunnel')
  const { tenant } = useAccount()
  const [platform, setPlatform] = useState<Platform | ''>(detectPlatform)
  const [release, setRelease] = useState<DownloadRelease | null>(null)
  const [params, setParams] = useSearchParams()

  useEffect(() => {
    const controller = new AbortController()
    fetch(latestReleaseApi, { signal: controller.signal })
      .then(async response => {
        if (!response.ok) return
        const latest: DownloadRelease = await response.json()
        if (typeof latest.tag_name === 'string' && Array.isArray(latest.assets) && !controller.signal.aborted)
          setRelease(latest)
      })
      .catch(() => { /* The download links already point to the latest Release page. */ })
    return () => controller.abort()
  }, [])
  const scene = scenarios.find(item => item.id === params.get('scenario'))
  const download = platform ? platforms[platform] : null
  const isPrivate = scene?.id === 'p2p' || scene?.id === 'l3'
  const login = window.location.protocol === 'https:' && window.location.origin !== 'https://ft.datawalk.cn'
    ? `login --portal ${window.location.origin}`
    : 'login'

  // 配对确认已独立成 /client/pair：旧版深链 /client?token=… 的书签与缓存链接在这里兜住。
  const token = params.get('token')
  if (token) return <Navigate to={`/client/pair?token=${encodeURIComponent(token)}`} replace />

  function selectScenario(scenario: Scenario) {
    const next = new URLSearchParams(params)
    next.set('scenario', scenario)
    setParams(next, { replace: true })
  }

  return <main className="grid w-full gap-6">
    <PageTitle title="快速上手" desc="下载 Windows 或 macOS 桌面版，或选择场景查看命令行操作步骤。" />
    <section aria-labelledby="desktop-download-title" className="flex flex-wrap items-center justify-between gap-4 rounded-2xl border border-border bg-card p-4 sm:p-6">
      <div className="flex min-w-0 items-start gap-3">
        <span className="flex size-10 shrink-0 items-center justify-center rounded-xl bg-primary-soft text-primary-soft-foreground">
          <Monitor aria-hidden className="size-5" />
        </span>
        <div className="grid gap-1">
          <h2 id="desktop-download-title" className="font-semibold">Windows 桌面版</h2>
          <p className="text-sm text-muted-foreground">适用于 Windows x64。安装版包含 L3 网络服务。</p>
        </div>
      </div>
      <div className="flex flex-wrap items-center gap-2">
        <Button asChild>
          <a href={releaseDownload(release, 'Desktop', 'Setup-windows-x64-unsigned.msi', ['FastTunnel-Setup-win-x64-unsigned.msi'])}><ArrowDownToLine />下载安装包（MSI，未签名）</a>
        </Button>
        <Button variant="outline" asChild>
          <a href={releaseDownload(release, 'Desktop', 'Portable-windows-x64.zip', ['FastTunnel-Desktop-win-x64.zip'])}>下载便携版（ZIP）</a>
        </Button>
      </div>
    </section>
    <section aria-labelledby="mac-desktop-download-title" className="flex flex-wrap items-center justify-between gap-4 rounded-2xl border border-border bg-card p-4 sm:p-6">
      <div className="flex min-w-0 items-start gap-3">
        <span className="flex size-10 shrink-0 items-center justify-center rounded-xl bg-primary-soft text-primary-soft-foreground">
          <Monitor aria-hidden className="size-5" />
        </span>
        <div className="grid gap-1">
          <h2 id="mac-desktop-download-title" className="font-semibold">macOS 桌面版</h2>
          <p className="text-sm text-muted-foreground">按芯片选择 ZIP，解压后打开 FastTunnel.app。</p>
        </div>
      </div>
      <div className="flex flex-wrap items-center gap-2">
        <Button variant="outline" asChild>
          <a href={releaseDownload(release, 'Desktop', 'Portable-macos-arm64.zip')}>下载 Apple 芯片版</a>
        </Button>
        <Button variant="outline" asChild>
          <a href={releaseDownload(release, 'Desktop', 'Portable-macos-x64.zip')}>下载 Intel 芯片版</a>
        </Button>
      </div>
    </section>
    <div className="min-w-0 rounded-2xl border border-border bg-card">
      <Step number={1} title="你想做什么？">
        <div className="grid gap-3 sm:grid-cols-2" role="group" aria-label="使用场景">
          {scenarios.map(item => <button key={item.id} type="button" aria-pressed={scene?.id === item.id}
            onClick={() => selectScenario(item.id)}
            className={`flex min-w-0 items-start gap-3 rounded-lg border p-3.5 text-left transition-colors focus-visible:outline-2 focus-visible:outline-ring ${scene?.id === item.id ? 'border-primary bg-primary/5' : 'hover:bg-muted/50'}`}>
            <item.icon aria-hidden className={`mt-0.5 size-5 shrink-0 ${scene?.id === item.id ? 'text-primary-soft-foreground' : 'text-muted-foreground'}`} />
            <span className="grid min-w-0 gap-1">
              <span className="text-sm font-semibold">{item.title}</span>
              <span className="text-xs leading-relaxed text-muted-foreground">{item.description}</span>
            </span>
            {scene?.id === item.id && <Check aria-hidden className="ml-auto size-4 shrink-0 text-primary-soft-foreground" />}
          </button>)}
        </div>
      </Step>
      {scene && <>
        <Step number={2} title={isPrivate ? '在两台设备上下载 CLI' : '下载 CLI'}>
          <div className="flex flex-wrap items-center gap-2">
            <select aria-label="客户端系统" value={platform} onChange={event => setPlatform(event.target.value as Platform | '')}
              className="h-9 max-w-full rounded-md border bg-background px-2.5 text-sm focus-visible:outline-2 focus-visible:outline-ring">
              <option value="" disabled>选择系统和架构</option>
              {Object.entries(platforms).map(([key, item]) => <option value={key} key={key}>{item.label}</option>)}
            </select>
            {download && <Button asChild><a href={releaseDownload(release, 'CLI', download.asset, download.legacy)}><ArrowDownToLine />下载命令行版</a></Button>}
          </div>
          {download && <Hint>{download.hint}</Hint>}
          {isPrivate && <Hint>如果两台设备的系统或芯片不同，分别选择对应的版本。</Hint>}
        </Step>
        {download && <>
          <Step number={3} title={isPrivate ? '两台设备登录同一账号' : '登录 FastTunnel 账号'}>
            <CopyValue label="复制登录命令" value={`${scene.id === 'l3' && download.os === 'mac' ? 'sudo -H ' : ''}${download.command} ${login}`} showLabel />
            <Hint>在终端运行命令，打开终端打印的网址，在网页点击「确认登录」，再回到终端。</Hint>
            {tenant && tenant.role !== 'owner' && <Hint>客户端登录需在自己拥有的工作空间确认。</Hint>}
          </Step>
          {scene.id === 'web' && <WebSteps command={download.command} tenantId={tenant?.id ?? (gatewayPreview ? 'preview' : null)} />}
          {scene.id === 'forward' && <ForwardSteps command={download.command} enabled={tenant?.tcpEnabled === true || gatewayPreview} />}
          {scene.id === 'p2p' && <PeerSteps command={download.command} />}
          {scene.id === 'l3' && <MeshSteps command={download.command} os={download.os} />}
        </>}
      </>}
    </div>
    {tenant?.role === 'owner' && <AccessSettings key={tenant.id} tenantId={tenant.id} command={download?.command ?? 'ftc'} />}
  </main>
}

function Hint({ children }: { children: ReactNode }) {
  return <p className="text-sm leading-relaxed text-muted-foreground">{children}</p>
}

const portNumber = (value: string) => /^\d{1,5}$/.test(value) && Number(value) >= 1 && Number(value) <= 65535 ? Number(value) : null

function PortField({ id, label, value, onChange, placeholder }: { id: string; label: string; value: string; onChange: (value: string) => void; placeholder?: string }) {
  const invalid = value !== '' && portNumber(value) === null
  return <div className="grid w-fit gap-1.5">
    <Label htmlFor={id}>{label}</Label>
    <Input id={id} className="w-32 font-mono" inputMode="numeric" maxLength={5} value={value} placeholder={placeholder}
      aria-invalid={invalid} aria-describedby={invalid ? `${id}-error` : undefined} onChange={event => onChange(event.target.value)} />
    {invalid && <p id={`${id}-error`} className="text-xs text-destructive">请输入 1 到 65535。</p>}
  </div>
}

function WebSteps({ command, tenantId }: { command: string; tenantId: string | null }) {
  const [port, setPort] = useState('3000')
  const valid = portNumber(port)
  return <>
    <Step number={4} title="运行 Web 发布命令">
      <Hint>先启动本地网站。如果本机地址是 <code>http://localhost:3000</code>，这里填 3000。</Hint>
      <PortField id="web-port" label="本地网站端口" value={port} onChange={setPort} />
      {valid !== null && <CopyValue label="复制 Web 发布命令" value={`${command} http ${valid}`} showLabel />}
    </Step>
    <Step number={5} title="打开并分享公网地址">
      <Hint>等待终端打印 HTTPS 地址，再用浏览器打开。转发期间保持终端运行，按 Ctrl+C 停止。</Hint>
      {tenantId && <WebAddress key={tenantId} tenantId={tenantId} />}
    </Step>
  </>
}

function WebAddress({ tenantId }: { tenantId: string }) {
  const [domain, setDomain] = useState<DomainRow | null>(null)
  const [state, setState] = useState<'loading' | 'loaded' | 'error'>('loading')
  useEffect(() => {
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout>
    const api = gatewayPreview ? previewApi : gatewayApi
    async function check() {
      try {
        if (document.hidden) return
        const { items } = await api.listDomains(tenantId, abort.signal)
        if (!abort.signal.aborted) {
          setDomain(items.find(item => item.kind === 'development') ?? null)
          setState('loaded')
        }
      } catch {
        if (!abort.signal.aborted) setState('error')
      } finally {
        if (!abort.signal.aborted) timer = setTimeout(() => void check(), 5000)
      }
    }
    void check()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [tenantId])

  const url = state === 'loaded' && domain?.usageState === 'online' && domain.servable ? domain.httpsUrl : null
  if (url) return <div className="grid gap-2 rounded-lg border p-3">
    <CopyValue label="复制公网地址" value={url} showLabel />
    <Button className="w-fit" size="sm" variant="outline" asChild><a href={url} target="_blank" rel="noreferrer">打开网站 <ArrowUpRight /></a></Button>
  </div>
  return <p className="text-xs text-muted-foreground" role="status">
    {state === 'loading' ? '正在检查公网地址…' : state === 'error' ? '暂时无法读取公网地址，会自动重试。'
      : domain?.usageState === 'online' ? '客户端已连接，正在等待 HTTPS 就绪。'
        : domain ? `等待客户端上线：${domain.hostname}` : '公网地址会在客户端发布后显示。'}
  </p>
}

function ForwardSteps({ command, enabled }: { command: string; enabled: boolean }) {
  const [protocol, setProtocol] = useState<Protocol>('tcp')
  const [remote, setRemote] = useState('')
  const [local, setLocal] = useState('')
  const remotePort = portNumber(remote)
  const localPort = portNumber(local)
  return <>
    <Step number={4} title="预留公网端口">
      {enabled ? <>
        <Hint>到地址页按所需协议预留端口。记录页面分配的公网主机和端口。</Hint>
        <Button variant="outline" className="w-fit" asChild><Link to="/tcp-addresses">前往 TCP / UDP 地址 <ArrowRight /></Link></Button>
      </> : <Alert><AlertDescription>当前工作空间尚未开通公网端口转发。开通后即可预留 TCP 或 UDP 地址。</AlertDescription></Alert>}
    </Step>
    {enabled && <>
      <Step number={5} title="填写端口并运行转发">
        <div className="flex flex-wrap items-start gap-3">
          <div className="grid gap-1.5">
            <Label htmlFor="forward-protocol">协议</Label>
            <select id="forward-protocol" value={protocol} onChange={event => { setProtocol(event.target.value as Protocol); setRemote('') }}
              className="h-9 rounded-md border bg-background px-3 text-sm">
              <option value="tcp">TCP</option><option value="udp">UDP</option>
            </select>
          </div>
          <PortField id="forward-remote" label="已预留的公网端口" value={remote} onChange={setRemote} />
          <PortField id="forward-local" label="本机服务端口" value={local} onChange={setLocal} />
        </div>
        {remotePort !== null && localPort !== null && <CopyValue label="复制转发命令" value={`${command} ${protocol} ${remotePort}:${localPort}`} showLabel />}
        <Hint>先启动本机服务，再运行生成的转发命令。</Hint>
      </Step>
      <Step number={6} title="从另一台设备连接公网地址">
        <Hint>在对应的客户端应用里填写预留的公网主机和端口，协议与转发命令保持一致。保持运行转发的终端打开。</Hint>
      </Step>
    </>}
  </>
}

function PeerSteps({ command }: { command: string }) {
  const [port, setPort] = useState('3389')
  const [target, setTarget] = useState('')
  const targetMatch = /^mesh-[0-9a-f]{6}:(\d{1,5})$/i.exec(target.trim())
  const validTarget = targetMatch && portNumber(targetMatch[1]) !== null
  return <>
    <Step number={4} title="在提供端共享本机 TCP 端口">
      <Hint>先启动要访问的服务，再共享它的本机端口。例如 Windows 远程桌面通常使用 TCP 3389。</Hint>
      <PortField id="peer-port" label="提供端本机端口" value={port} onChange={setPort} />
      {portNumber(port) !== null && <CopyValue label="复制共享命令" value={`${command} p2p share ${portNumber(port)}`} showLabel />}
    </Step>
    <Step number={5} title="在访问端查找端口并发起打洞">
      <CopyValue label="复制查询命令" value={`${command} p2p list`} showLabel />
      <Label htmlFor="peer-target">粘贴列表里的目标</Label>
      <Input id="peer-target" className="max-w-sm font-mono" placeholder="mesh-000002:3389" value={target}
        aria-invalid={target !== '' && !validTarget} onChange={event => setTarget(event.target.value)} />
      {validTarget && <CopyValue label="复制打洞命令" value={`${command} p2p connect ${target.trim().toLowerCase()}`} showLabel />}
      {target !== '' && !validTarget && <Hint>请复制完整的设备 ID 和 TCP 端口，例如 <code>mesh-000002:3389</code>。</Hint>}
    </Step>
    <Step number={6} title="用应用连接本机入口">
      <Hint>UDP 直连成功后，终端会打印 <code>127.0.0.1:端口</code>。把这个地址填进 SSH、远程桌面或其他 TCP 应用。两端都保持终端运行。</Hint>
      <Hint>如果打洞失败，请检查两端 UDP 网络。也可以选择 L3 组网，通过虚拟 IP 访问。</Hint>
    </Step>
  </>
}

function MeshSteps({ command, os }: { command: string; os: ClientOs }) {
  const meshCommand = {
    windows: `${command} mesh`,
    linux: 'sudo env XDG_DATA_HOME="${XDG_DATA_HOME:-$HOME/.local/share}" ' + command + ' mesh',
    mac: `sudo -H ${command} mesh`,
  }[os]
  return <>
    <Step number={4} title="准备虚拟网卡权限">
      {os === 'windows' && <Hint>在两台 Windows 设备上，以同一个本机用户打开管理员 PowerShell，再进入 CLI 解压目录。Windows CLI 包随附 Wintun 驱动。</Hint>}
      {os === 'linux' && <Hint>在每台 Linux 设备上确认已安装 iproute2 并可用 <code>/dev/net/tun</code>。下一步用 sudo 创建网卡，同时沿用刚才登录的凭据。</Hint>}
      {os === 'mac' && <Hint>登录和创建网卡都用 <code>sudo -H</code>，让组网进程读取刚才保存的凭据。</Hint>}
    </Step>
    <Step number={5} title="在两台设备上加入个人私网">
      <CopyValue label="复制组网命令" value={meshCommand} showLabel />
      <Hint>保持两端终端运行。客户端会自动建网卡，并显示本机和同账号在线成员的虚拟 IP。</Hint>
    </Step>
    <Step number={6} title="用虚拟 IP 访问另一台设备">
      <Hint>从终端找到对端的虚拟 IP，用 <code>ping 对端虚拟IP</code> 测试，也可以把 IP 填入 SSH、远程桌面等应用。按 Ctrl+C 退出组网。</Hint>
    </Step>
  </>
}

function AccessSettings({ tenantId, command }: { tenantId: string; command: string }) {
  const [open, setOpen] = useState(false)
  const [access, setAccess] = useState<{ available: boolean; active: boolean } | null>(null)
  const [credential, setCredential] = useState<{ token: string; agentUrl: string } | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    if (!open || gatewayPreview) return
    const abort = new AbortController()
    void tunnelAccess.status(tenantId, abort.signal).then(value => {
      if (!abort.signal.aborted) setAccess(value)
    }).catch((reason: Error) => {
      if (!abort.signal.aborted) setError(reason.message)
    })
    return () => abort.abort()
  }, [tenantId, open])

  async function update(action: 'issue' | 'replace' | 'revoke') {
    if (action !== 'issue' && !window.confirm('此操作会让旧节点令牌失效，并断开使用它的连接。确定继续？')) return
    setBusy(true)
    setError('')
    try {
      if (action === 'revoke') {
        await tunnelAccess.revoke(tenantId)
        setCredential(null)
        setAccess({ available: true, active: false })
      } else {
        const value = await tunnelAccess.issue(tenantId, action === 'replace')
        setCredential(value)
        setAccess({ available: true, active: true })
      }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '更新节点令牌失败。')
    } finally {
      setBusy(false)
    }
  }

  if (gatewayPreview) return null
  return <details className="rounded-2xl border border-border bg-card p-4" onToggle={event => setOpen(event.currentTarget.open)}>
    <summary className="w-fit cursor-pointer text-sm font-medium">节点令牌管理</summary>
    {open && <div className="mt-3 grid gap-2">
      <Hint>供使用节点令牌的公网转发脚本管理接入配置。</Hint>
      {access?.available && <div className="flex flex-wrap gap-2">
        <Button variant="outline" size="sm" disabled={busy} onClick={() => void update(access.active ? 'replace' : 'issue')}>
          {access.active ? '更换令牌' : '签发令牌'}
        </Button>
        {access.active && <Button variant="ghost" size="sm" disabled={busy} onClick={() => void update('revoke')}>撤销令牌</Button>}
      </div>}
      {credential && <CopyValue label="复制节点令牌登录命令" value={`${command} login ${credential.agentUrl} ${credential.token}`} showLabel />}
      {access?.available === false && <Hint>节点令牌服务暂不可用。</Hint>}
      {error && <Alert variant="destructive"><AlertDescription>{error}</AlertDescription></Alert>}
    </div>}
  </details>
}
