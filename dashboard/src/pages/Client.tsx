import { Link } from 'react-router-dom'
import { useEffect, useState } from 'react'
import { Cpu, Download, ExternalLink, Laptop, Monitor, Terminal } from 'lucide-react'
import type { LucideIcon } from 'lucide-react'
import type { ReactNode } from 'react'
import { Badge, Hint, useBrowserTitle } from '../components/ui'
import { Alert, AlertDescription } from '../components/ui/alert'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '../components/ui/card'
import { Button } from '../components/ui/button'
import { useAccount } from '../components/ControlAccount'
import { CopyValue } from '../components/CopyValue'
import { clientExecutable, gatewayApi, gatewayPreview, tunnelAccess } from '../api/gateway'

const RELEASES = 'https://github.com/FastTunnel/FastTunnel/releases'
const asset = (name: string) => `${RELEASES}/latest/download/${name}`

type Platform = { name: string; icon: LucideIcon; file: string; size: string; note: string }

const platforms: Platform[] = [
  { name: 'Windows x64', icon: Monitor, file: 'FastTunnel-Client-aot-win-x64.zip', size: '约 30 MB', note: '免装 .NET，解压即用的单文件版' },
  { name: 'macOS · Apple 芯片', icon: Laptop, file: 'FastTunnel-Client-aot-osx-arm64.tar.gz', size: '约 30 MB', note: 'M 系列芯片，免装 .NET 的单文件版' },
  { name: 'Linux x64', icon: Terminal, file: 'FastTunnel-Client-aot-linux-x64.tar.gz', size: '约 28 MB', note: '免装 .NET，解压即用的单文件版' },
  { name: '跨平台 · 任意架构', icon: Cpu, file: 'FastTunnel-Client-dependent-any.tar.gz', size: '约 1 MB', note: 'Intel Mac 等架构走这份；需目标机已装 .NET 11 运行时' },
]

function Step({ n, title, children }: { n: number; title: string; children: ReactNode }) {
  return (
    <div className="flex gap-3">
      <span className="mt-0.5 flex size-6 shrink-0 items-center justify-center rounded-full bg-primary text-xs font-semibold text-primary-foreground">{n}</span>
      <div className="grid gap-2">
        <p className="text-sm font-medium">{title}</p>
        <div className="grid gap-2 text-sm text-muted-foreground">{children}</div>
      </div>
    </div>
  )
}

export function ClientCenter() {
  useBrowserTitle('FastTunnel 云服务门户')
  const { tenant } = useAccount()

  return (
    <div className="grid gap-8">
      <section className="grid gap-4">
        <div className="grid gap-1">
          <h2 className="text-lg font-semibold tracking-tight">下载客户端</h2>
          <Hint>客户端负责把你内网的服务接到公网。各包内容一致，按系统任选其一，均从 GitHub Releases 取最新版；Apple 芯片优先选 macOS 单文件版，其它架构走跨平台包。</Hint>
        </div>
        <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
          {platforms.map(({ name, icon: Icon, file, size, note }) => (
            <Card key={file} className="min-w-0">
              <CardHeader>
                <CardTitle className="flex items-center gap-2">
                  <span className="flex size-8 items-center justify-center rounded-lg bg-muted text-foreground"><Icon className="size-4" /></span>
                  {name}
                </CardTitle>
                <CardDescription>{note}</CardDescription>
              </CardHeader>
              <CardContent className="grid gap-3">
                <Button asChild>
                  <a href={asset(file)} target="_blank" rel="noreferrer"><Download />下载</a>
                </Button>
                <div className="flex items-center justify-between gap-2">
                  <code className="break-all font-mono text-xs text-muted-foreground">{file}</code>
                  <Badge tone="info">{size}</Badge>
                </div>
              </CardContent>
            </Card>
          ))}
        </div>
        <p className="text-sm text-muted-foreground">
          查看全部版本与校验和：
          <a href={RELEASES} target="_blank" rel="noreferrer" className="ml-1 inline-flex items-center gap-1 underline underline-offset-4">
            Release 页面 <ExternalLink className="size-3.5" />
          </a>
        </p>
      </section>

      <section className="grid gap-4">
        <div className="grid gap-1">
          <h2 className="text-lg font-semibold tracking-tight">接入并发布隧道</h2>
        </div>
        <Card className="min-w-0">
          <CardContent className="grid gap-6">
            {tenant && !gatewayPreview
              ? <TunnelSetup key={tenant.id} tenantId={tenant.id} owner={tenant.role === 'owner'} tcpEnabled={tenant.tcpEnabled} />
              : <Hint>登录并选择工作空间后即可接入客户端。</Hint>}
          </CardContent>
        </Card>
      </section>
    </div>
  )
}

function TunnelSetup({ tenantId, owner, tcpEnabled }: { tenantId: string; owner: boolean; tcpEnabled: boolean }) {
  const [login, setLogin] = useState('')
  const [domain, setDomain] = useState<{ id: string; hostname: string } | null>(null)
  const [busy, setBusy] = useState(false)
  const [notice, setNotice] = useState('')
  const [domainError, setDomainError] = useState(false)

  useEffect(() => {
    const abort = new AbortController()
    void gatewayApi.listDomains(tenantId, abort.signal).then(({ items }) => {
      if (!abort.signal.aborted) setDomain(items.find((item) => item.kind === 'development') ?? null)
    }).catch(() => { if (!abort.signal.aborted) setDomainError(true) })
    return () => abort.abort()
  }, [tenantId])

  async function changeAccess(revoke: boolean) {
    const message = revoke ? '撤销令牌会断开当前隧道。确定撤销？' : '如果工作空间已有令牌，生成新令牌会使旧令牌失效。继续？'
    if (!window.confirm(message)) return
    setBusy(true)
    setNotice('')
    try {
      if (revoke) {
        await tunnelAccess.revoke(tenantId)
        setLogin('')
        setNotice('已撤销接入令牌。')
      } else {
        const access = await tunnelAccess.issue(tenantId)
        setLogin(`${clientExecutable()} login ${access.agentUrl} ${access.token}`)
      }
    } catch (error) {
      setNotice(error instanceof Error ? error.message : '无法更新接入令牌。')
    } finally {
      setBusy(false)
    }
  }

  return <>
    <Step n={1} title="授权客户端">
      {owner ? <>
        <div className="flex flex-wrap gap-2">
          <Button size="sm" disabled={busy} onClick={() => void changeAccess(false)}>生成接入令牌</Button>
          <Button size="sm" variant="outline" disabled={busy} onClick={() => void changeAccess(true)}>撤销接入令牌</Button>
        </div>
        <p>一个工作空间使用一个发布令牌，同一时刻由一个客户端发布。重新生成令牌会断开现有客户端。</p>
        {login && <>
          <p>令牌仅显示这一次。请在客户端目录运行这条登录命令。</p>
          <CopyValue label="复制客户端登录命令" value={login} />
        </>}
        {notice && <Alert><AlertDescription>{notice}</AlertDescription></Alert>}
      </> : <p>请由工作空间所有者授权发布客户端。</p>}
    </Step>
    <Step n={2} title="发布本地 HTTP 服务">
      {domain ? <>
        <p>启动本地 8080 端口上的服务后，运行命令发布到工作空间的开发域名。</p>
        <CopyValue label="复制 HTTPS 隧道启动命令" value={`${clientExecutable()} http 8080`} />
        <Link to={`/domains/${domain.id}`} className="underline underline-offset-4">查看 {domain.hostname} 在线状态</Link>
      </> : <Link to="/domains" className="underline underline-offset-4">{domainError ? '未能读取开发域名，前往域名页重试' : '前往域名页查看可用地址和启动命令'}</Link>}
      {tcpEnabled && <Link to="/tcp-addresses" className="underline underline-offset-4">使用固定 TCP 地址</Link>}
      <p>使用跨平台包时，命令以 <code>dotnet FastTunnel.Client.dll</code> 开头。</p>
      <p>按 Ctrl+C 停止转发，预留地址仍归工作空间。</p>
    </Step>
  </>
}
