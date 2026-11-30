import { useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { ArrowDownToLine, ArrowUpRight, Check, ChevronDown, CircleHelp, Copy, Globe, Monitor, Terminal } from 'lucide-react'
import { toast, useBrowserTitle } from '../components/ui'
import { Alert, AlertDescription } from '../components/ui/alert'
import { Badge } from '../components/ui/badge'
import { Button } from '../components/ui/button'
import { Input } from '../components/ui/input'
import { Label } from '../components/ui/label'
import { useAccount } from '../components/ControlAccount'
import { CopyValue, tryCopy } from '../components/CopyValue'
import { ControlError, gatewayApi, gatewayPreview, tunnelAccess } from '../api/gateway'
import type { DomainRow } from '../api/gateway'
import { previewApi } from './GatewayPreview'

const releases = 'https://github.com/FastTunnel/FastTunnel/releases'

// C 端后台只挂命令行版：桌面客户端暂不在门户展示，下载与首次配置都走 CLI。
const platforms = {
  windows: {
    label: 'Windows x64', cli: 'FastTunnel-Client-aot-win-x64.zip',
    cliHint: '解压后打开包含 FastTunnel.Client.exe 的文件夹，右键空白处，选择「在终端中打开」，使用 PowerShell。',
  },
  mac: {
    label: 'macOS · Apple 芯片', cli: 'FastTunnel-Client-aot-osx-arm64.tar.gz',
    cliHint: '解压后，在「终端」里输入 cd 和一个空格，把解压后的文件夹拖进终端，再按回车。',
  },
  linux: {
    label: 'Linux x64', cli: 'FastTunnel-Client-aot-linux-x64.tar.gz',
    cliHint: '解压后，在终端里用 cd 进入包含 FastTunnel.Client 的文件夹。',
  },
  portable: {
    label: '跨平台 · 含 Intel Mac', cli: 'FastTunnel-Client-dependent-any.tar.gz',
    cliHint: '安装 .NET 11 ASP.NET Core Runtime，解压客户端，然后在终端进入包含 FastTunnel.Client.dll 的文件夹。',
  },
} as const

type Platform = keyof typeof platforms
type AccessStatus = { available: boolean; active: boolean; port: number | null }
type SetupAccess = { token: string; agentUrl: string }

function detectPlatform(): Platform {
  const agent = navigator.userAgent
  if (/Android|iPhone|iPad/i.test(agent)) return 'portable'
  if (/Windows/i.test(agent)) return 'windows'
  if (/Macintosh/i.test(agent)) return 'mac'
  return /Linux/i.test(agent) ? 'linux' : 'portable'
}

function SetupStep({ number, title, children }: { number: number; title: string; children: ReactNode }) {
  return <section className="grid grid-cols-[2rem_minmax(0,1fr)] gap-x-3 border-b px-4 py-5 last:border-b-0 sm:gap-x-4 sm:px-6 sm:py-6">
    <span aria-hidden className="flex size-8 items-center justify-center rounded-full border bg-muted font-mono text-sm font-semibold">{number}</span>
    <div className="grid min-w-0 gap-3">
      <h2 className="min-h-8 content-center text-base font-semibold">{title}</h2>
      {children}
    </div>
  </section>
}

export function ClientCenter() {
  useBrowserTitle('快速上手 · FastTunnel')
  const { tenant } = useAccount()
  const [selectedPlatform, setPlatform] = useState<Platform>(detectPlatform)
  const platform = platforms[selectedPlatform]
  const [params, setParams] = useSearchParams()
  const [pairing] = useState(() => params.get('token'))

  useEffect(() => {
    // 配对码只在确认这一步有用，留在地址栏里会被浏览器历史和截图带走。
    if (params.get('token')) setParams({}, { replace: true })
  }, [params, setParams])

  return <main className="mx-auto grid w-full max-w-5xl gap-6">
    <header className="grid gap-2">
      <h1 className="text-2xl font-semibold tracking-tight sm:text-3xl">把本地网站发布到公网</h1>
      <p className="max-w-2xl text-sm text-muted-foreground">下载并配置一次。以后在终端运行一条命令，就能把电脑上正在运行的网站分享出去。</p>
      {gatewayPreview && <p className="text-xs text-muted-foreground">本地预览 · 配置命令与公网地址都是演示数据</p>}
    </header>
    <div className="grid items-start gap-5 lg:grid-cols-[minmax(0,1fr)_minmax(15rem,19rem)]">
      <div className="min-w-0 rounded-xl border bg-card">
        {pairing && <PairingApproval tenantId={tenant?.id ?? null} tenantName={tenant?.name ?? null} owner={tenant?.role === 'owner' || gatewayPreview} pairing={pairing} />}
        <SetupStep number={1} title="下载客户端">
          <div className="flex flex-wrap items-center gap-2">
            <div className="relative">
              <Monitor aria-hidden className="pointer-events-none absolute top-2.5 left-3 size-4 text-muted-foreground" />
              <select aria-label="客户端系统" className="h-9 max-w-full appearance-none rounded-md border bg-background pr-8 pl-9 text-sm focus-visible:outline-2 focus-visible:outline-ring" value={selectedPlatform} onChange={event => setPlatform(event.target.value as Platform)}>
                {Object.entries(platforms).map(([key, option]) => <option key={key} value={key}>{option.label}</option>)}
              </select>
              <ChevronDown aria-hidden className="pointer-events-none absolute top-2.5 right-2.5 size-4 text-muted-foreground" />
            </div>
            <Button asChild><a href={`${releases}/latest/download/${platform.cli}`}><ArrowDownToLine />下载命令行版</a></Button>
          </div>
          <p className="text-sm text-muted-foreground">{platform.cliHint}</p>
          <a href={releases} className="w-fit text-xs text-muted-foreground underline underline-offset-4" target="_blank" rel="noreferrer">历史版本与校验和</a>
        </SetupStep>
        {tenant || gatewayPreview
          ? <TunnelSetup key={tenant?.id ?? 'preview'} tenantId={tenant?.id ?? 'preview'} owner={tenant?.role === 'owner' || gatewayPreview} tcpEnabled={tenant?.tcpEnabled ?? false} platform={selectedPlatform} />
          : <div className="p-5 text-sm text-muted-foreground">选择工作空间后即可配置客户端。</div>}
      </div>
      <aside className="grid gap-5">
        <div className="rounded-xl border bg-card p-5">
          <h2 className="mb-3 flex items-center gap-2 text-sm font-semibold"><CircleHelp className="size-4 text-muted-foreground" />找不到本地端口？</h2>
          <p className="text-sm leading-relaxed text-muted-foreground">先在这台电脑上打开你的网站。如果地址是 <code className="text-foreground">http://localhost:3000</code>，就填 <strong className="text-foreground">3000</strong>。</p>
        </div>
        <div className="rounded-xl border bg-card p-5">
          <h2 className="mb-3 flex items-center gap-2 text-sm font-semibold"><Terminal className="size-4 text-muted-foreground" />命令速查</h2>
          <p className="mb-3 text-xs leading-relaxed text-muted-foreground">客户端用子命令开隧道，和 ngrok 一样。运行 <code className="text-foreground">--help</code> 查看完整帮助。</p>
          <dl className="grid gap-2 text-xs">
            {[
              ['http 8080', '把本机 8080 发布到公网域名'],
              ['tcp 2222:22', '公网 2222 转到本机 SSH'],
              ['udp 5353:53', 'UDP 端口映射'],
              ['start', '按配置常驻运行'],
              ['config', '查看本机接入凭据'],
              ['p2p-enroll', '用入网码注册 P2P 设备'],
              ['p2p-pair', '无服务端手动配对'],
            ].map(([command, desc]) => <div key={command} className="grid gap-0.5">
              <dt className="font-mono text-foreground">{command}</dt>
              <dd className="text-muted-foreground">{desc}</dd>
            </div>)}
          </dl>
          <p className="mt-3 text-xs leading-relaxed text-muted-foreground">固定 TCP/UDP 端口需先在工作空间预留，再写成 <code className="text-foreground">公网端口:本机端口</code>；暂不支持只给本机端口随机分配。<code className="text-foreground">--domain</code> 只能用本工作空间已注册并验证的域名，否则客户端会报 <code className="text-foreground">ERR_FASTTUNNEL_3101</code> 并退出。</p>
          <div className="mt-3 flex flex-wrap gap-3 text-xs">
            <Link to="/p2p" className="underline underline-offset-4">P2P 使用指南</Link>
            <Link to="/p2p/l3" className="underline underline-offset-4">L3 组网</Link>
          </div>
        </div>
      </aside>
    </div>
  </main>
}

function PairingApproval({ tenantId, tenantName, owner, pairing }: { tenantId: string | null; tenantName: string | null; owner: boolean; pairing: string }) {
  const [state, setState] = useState<'idle' | 'busy' | 'done' | 'failed'>('idle')
  const [error, setError] = useState('')

  async function approve() {
    if (!tenantId) return
    if (gatewayPreview) {
      setState('done')
      return
    }
    setState('busy')
    setError('')
    try {
      await tunnelAccess.approvePairing(tenantId, pairing)
      setState('done')
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '确认失败，请在客户端重新发起登录。')
      setState('failed')
    }
  }

  return <section className="grid gap-3 border-b px-4 py-5 sm:gap-4 sm:px-6 sm:py-6">
    <h2 className="text-base font-semibold">确认客户端登录</h2>
    {state === 'done'
      ? <p className="flex items-start gap-2 text-sm"><Check className="mt-0.5 size-4 shrink-0 text-emerald-500" />已确认。回到客户端，它会自动拿到接入令牌并保存。</p>
      : <>
        {tenantId
          ? <p className="text-sm text-muted-foreground">这台电脑将接入工作空间 <strong className="text-foreground">{tenantName}</strong>，确认后客户端自动拿到令牌，不需要复制粘贴。</p>
          : <p className="text-sm text-muted-foreground">客户端正在等这一步确认，不需要复制粘贴令牌。</p>}
        {!tenantId && <p className="text-sm text-muted-foreground">登录后选择工作空间即可确认。</p>}
        {tenantId && !owner && <p className="text-sm text-muted-foreground">只有工作空间所有者能确认客户端登录。</p>}
        {tenantId && owner && <Button className="w-fit" disabled={state === 'busy'} onClick={() => void approve()}>{state === 'busy' ? '正在确认…' : '确认登录'}</Button>}
        {error && <Alert variant="destructive"><AlertDescription>{error}</AlertDescription></Alert>}
      </>}
  </section>
}

function usesPowerShell(platform: Platform): boolean {
  return platform === 'windows' || (platform === 'portable' && detectPlatform() === 'windows')
}

function shellArgument(value: string, powerShell: boolean): string {
  return `'${value.replaceAll("'", powerShell ? "''" : "'\\''")}'`
}

function tunnelShortcut(platform: Platform, agentUrl?: string): string {
  const powerShell = usesPowerShell(platform)
  const command = platform === 'portable' ? 'dotnet ./FastTunnel.Client.dll'
    : platform === 'windows' ? './FastTunnel.Client.exe' : './FastTunnel.Client'

  if (powerShell) {
    const login = agentUrl
      ? `if ($args.Count -eq 2 -and $args[0] -eq 'login') { ${command} login ${shellArgument(agentUrl, true)} $args[1]; return }; `
      : ''
    return `Remove-Item Alias:ftp -ErrorAction SilentlyContinue; function ftp { ${login}${command} @args }`
  }

  const login = agentUrl
    ? `if [ "$#" -eq 2 ] && [ "$1" = login ]; then ${command} login ${shellArgument(agentUrl, false)} "$2"; return; fi; `
    : ''
  return `ftp() { ${login}${command} "$@"; }`
}

function TerminalCommand({ command, label, children }: { command: string; label: string; children: ReactNode }) {
  const [manual, setManual] = useState(false)

  async function copy() {
    // 复制失败不弹「请手动复制」了事：这条命令要整段贴进终端，直接把可全选的文块摊开。
    if (await tryCopy(command)) toast('已复制')
    else setManual(true)
  }

  return <div className="grid gap-2">
    {children}
    <Button className="w-fit" size="sm" variant="outline" onClick={() => void copy()}><Copy />{label}</Button>
    {manual && <p className="break-all rounded-md border bg-muted/25 p-2 font-mono text-xs" role="status">{command}</p>}
  </div>
}

function TunnelSetup({ tenantId, owner, tcpEnabled, platform }: { tenantId: string; owner: boolean; tcpEnabled: boolean; platform: Platform }) {
  const [access, setAccess] = useState<AccessStatus | null>(gatewayPreview ? { available: true, active: false, port: null } : null)
  const [setup, setSetup] = useState<SetupAccess | null>(null)
  const [accessError, setAccessError] = useState('')
  const [refreshAccess, setRefreshAccess] = useState(0)
  const [domain, setDomain] = useState<DomainRow | null>(null)
  const [domainState, setDomainState] = useState<'loading' | 'loaded' | 'error'>('loading')
  const [refreshDomain, setRefreshDomain] = useState(0)
  const [busy, setBusy] = useState(false)
  const [previewOnline, setPreviewOnline] = useState(false)
  const [port, setPort] = useState('3000')
  const validPort = /^\d{1,5}$/.test(port) && Number(port) >= 1 && Number(port) <= 65535

  useEffect(() => {
    if (!owner || gatewayPreview) return
    const abort = new AbortController()
    void tunnelAccess.status(tenantId, abort.signal).then(value => {
      if (!abort.signal.aborted) setAccess(value)
    }).catch((error: Error) => {
      if (!abort.signal.aborted) setAccessError(error.message)
    })
    return () => abort.abort()
  }, [tenantId, owner, refreshAccess])

  useEffect(() => {
    // 端口以服务端保存的为准：换浏览器、换电脑打开这个页面，看到的都是客户端真正会用的那个值。
    if (access?.port != null) setPort(String(access.port))
  }, [access?.port])

  useEffect(() => {
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout>
    const api = gatewayPreview ? previewApi : gatewayApi
    async function check() {
      try {
        if (document.hidden) return
        const { items } = await api.listDomains(tenantId, abort.signal)
        if (abort.signal.aborted) return
        setDomain(items.find(item => item.kind === 'development') ?? null)
        setDomainState('loaded')
      } catch {
        if (!abort.signal.aborted) setDomainState('error')
      } finally {
        if (!abort.signal.aborted) timer = setTimeout(() => void check(), 5000)
      }
    }
    void check()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [tenantId, refreshDomain])

  async function changeAccess(action: 'create' | 'replace' | 'revoke') {
    if (gatewayPreview) {
      setSetup({ agentUrl: 'https://agent.example.net', token: 'preview-token' })
      setAccess({ available: true, active: true, port: null })
      return
    }
    if (busy) return
    if (action !== 'create' && !window.confirm(action === 'replace'
      ? '更换后，原配置会失效，正在运行的隧道也会断开。确定更换？'
      : '撤销后，正在运行的隧道会断开。确定撤销？')) return
    setBusy(true)
    setAccessError('')
    try {
      if (action === 'revoke') {
        await tunnelAccess.revoke(tenantId)
        setSetup(null)
        setAccess({ available: access?.available === true, active: false, port: access?.port ?? null })
      } else {
        const config = await tunnelAccess.issue(tenantId, action === 'replace')
        setSetup(config)
        setAccess({ available: true, active: true, port: null })
      }
    } catch (error) {
      setAccessError(error instanceof Error ? error.message : '更新失败，请重试。')
      if (error instanceof ControlError && error.code === 'tunnel_access_exists') {
        setRefreshAccess(value => value + 1)
      }
    } finally {
      setBusy(false)
    }
  }

  const online = domainState === 'loaded' && (gatewayPreview ? previewOnline : domain?.usageState === 'online')
  const publicUrl = domain?.servable === true ? domain.httpsUrl : null
  const ready = online && publicUrl != null
  const shortcut = tunnelShortcut(platform, setup?.agentUrl)

  return <>
    <SetupStep number={2} title="首次登录客户端">
      {!owner ? <p className="text-sm text-muted-foreground">首次配置需要由工作空间所有者完成。</p>
        : setup ? null
        : access?.active ? <>
          <p className="flex items-start gap-2 text-sm"><Check className="mt-0.5 size-4 shrink-0 text-emerald-500" />如果这台电脑已登录，打开原客户端文件夹的终端就能继续。</p>
        </>
        : access?.available ? <>
          <p className="text-sm text-muted-foreground">首次登录只需复制一条带令牌的命令，客户端会自动保存。</p>
          <Button className="w-fit" variant="outline" disabled={busy} onClick={() => void changeAccess('create')}>{busy ? '正在准备…' : '获取登录命令'}</Button>
        </>
        : <p className="text-sm text-muted-foreground">{access ? '接入服务暂不可用，请稍后重试。' : accessError ? '未能读取配置状态。' : '正在检查客户端配置…'}</p>}
      {owner && access?.active && <TerminalCommand key={shortcut} command={shortcut} label="复制终端设置">
        <p className="text-sm text-muted-foreground">先把终端设置粘贴到客户端文件夹的终端，为当前终端启用 <code>ftp</code>。</p>
      </TerminalCommand>}
      {setup && <TerminalCommand key={setup.token} command={`ftp login ${shellArgument(setup.token, usesPowerShell(platform))}`} label="复制登录命令">
        <code className="text-sm">ftp login &lt;令牌&gt;</code>
        <p className="text-sm text-muted-foreground">把登录命令粘贴到同一个终端。看到「已保存」就可以发布。</p>
      </TerminalCommand>}
      {setup && !gatewayPreview && <TerminalCommand command={setup.token} label="复制接入令牌">
        <p className="text-sm text-muted-foreground">用其它方式配置时，可以直接取用接入令牌。</p>
      </TerminalCommand>}
      {owner && ((!access && accessError) || access?.available === false) && <Button className="w-fit" variant="outline" size="sm" onClick={() => { setAccessError(''); setRefreshAccess(value => value + 1) }}>重新检查</Button>}
      {owner && access?.active && <p className="text-xs text-muted-foreground">换终端时只需重新启用 <code>ftp</code>。</p>}
      {accessError && <Alert variant="destructive"><AlertDescription>{accessError}</AlertDescription></Alert>}
      {owner && access?.active && !gatewayPreview && <details className="text-sm text-muted-foreground">
        <summary className="w-fit cursor-pointer">接入设置</summary>
        <div className="mt-2 grid gap-2">
          <p>原配置丢失时可以更换。更换或撤销会断开当前隧道。</p>
          <div className="flex flex-wrap gap-2">
            <Button variant="outline" size="sm" disabled={busy || !access.available} onClick={() => void changeAccess('replace')}>更换配置</Button>
            <Button variant="ghost" size="sm" disabled={busy} onClick={() => void changeAccess('revoke')}>撤销配置</Button>
          </div>
        </div>
      </details>}
    </SetupStep>
    <SetupStep number={3} title="启动公网访问">
      <div className="grid w-fit gap-2">
        <Label htmlFor="local-port">本地网站端口</Label>
        <Input id="local-port" className="w-28 font-mono" inputMode="numeric" maxLength={5} value={port} aria-invalid={!validPort} aria-describedby="port-description" onChange={event => setPort(event.target.value)} />
      </div>
      {validPort ? <>
        <p id="port-description" className="text-sm text-muted-foreground">先在第二步启用 <code>ftp</code>，再把这条命令粘贴到同一个终端。发布期间请保持终端打开。</p>
        <CopyValue label="复制发布命令" value={`ftp http ${Number(port)}`} disabled={owner && access?.active !== true} showLabel />
      </> : <p id="port-description" className="text-sm text-destructive">请输入 1 到 65535 之间的端口。</p>}
      <div className="grid min-w-0 gap-2.5 rounded-lg border bg-muted/25 p-3 sm:p-4">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h3 className="flex items-center gap-2 text-sm font-medium"><Globe className="size-4 text-muted-foreground" />公网地址</h3>
          <Badge variant={ready ? 'default' : 'secondary'} role="status">{ready ? '已上线' : online ? '等待 HTTPS' : domainState === 'error' ? '状态读取失败' : domainState === 'loading' ? '检查中' : domain ? '等待客户端' : '未分配'}</Badge>
        </div>
        {ready ? <div className="grid gap-2">
          <CopyValue label="复制公网地址" value={publicUrl} showLabel />
          {!gatewayPreview && <Button asChild className="w-fit" variant="outline" size="sm"><a href={publicUrl} target="_blank" rel="noreferrer">打开网站 <ArrowUpRight /></a></Button>}
        </div> : <>
          {domain && <p className="break-all font-mono text-xs text-muted-foreground">{domain.hostname}</p>}
          <p className="text-xs text-muted-foreground">{online ? '客户端已连接，平台证书就绪后即可访问。' : domainState === 'error' ? '稍后会自动重试。' : domain ? '运行发布命令后，状态会自动更新。' : domainState === 'loaded' ? '工作空间还没有默认域名。' : '正在读取工作空间的默认域名。'}</p>
        </>}
        {domainState === 'error' && <Button variant="outline" size="sm" className="w-fit" onClick={() => setRefreshDomain(value => value + 1)}>刷新状态</Button>}
        {domain && !domain.servable && <Link to={`/domains/${domain.id}`} className="w-fit text-xs underline underline-offset-4">查看域名状态</Link>}
        {gatewayPreview && <Button variant="outline" size="sm" className="w-fit" disabled={!setup || !validPort} onClick={() => setPreviewOnline(value => !value)}>{previewOnline ? '模拟停止' : '模拟上线'}</Button>}
      </div>
      <p className="flex items-center gap-2 text-xs text-muted-foreground"><Terminal className="size-3.5 shrink-0" />在终端按 Ctrl+C 可停止转发。</p>
      {tcpEnabled && <Link to="/tcp-addresses" className="w-fit text-xs underline underline-offset-4">需要转发 TCP？</Link>}
    </SetupStep>
  </>
}
