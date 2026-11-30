import { useCallback, useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { AlertTriangle, ArrowUpRight, Cable, Gauge, Globe2, Network } from 'lucide-react'
import { ControlError, gatewayApi, gatewayPreview, listOperations } from '@/api/gateway'
import type { AddressRow, DomainRow, OperationRow, Quota, RegionInfo } from '@/api/gateway'
import { AccountBar, useAccount } from '@/components/ControlAccount'
import { previewApi } from './GatewayPreview'
import { Badge, Empty, Hint, Panel, Stats, describeError, useBrowserTitle } from '@/components/ui'
import type { StatItem } from '@/components/ui'
import { Alert, AlertDescription } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Skeleton } from '@/components/ui/skeleton'

/**
 * C 端门户首屏：把当前工作空间的域名、TCP 地址、配额与近期后台操作汇总成一眼能看懂的状态。
 *
 * 它不引入新接口，全部复用「公网接入」两页已有的读端点，所以显示的数字和点进详情页看到的完全一致——
 * 概览只是把分散在两个列表页的关键信号（在线数、待处理数、配额余量）提到首屏，而不是另算一套口径。
 */

const operationKindLabels: Record<string, string> = { dns_check: '检查 DNS', issue_cert: '签发证书', renew_cert: '续期证书', release_port: '回收端口' }
const operationStateLabels: Record<string, string> = { pending: '排队中', running: '执行中', succeeded: '已完成', failed: '失败', superseded: '已被取代' }

function time(value: string | null): string {
  return value ? new Date(value).toLocaleString('zh-CN', { hour12: false }) : '—'
}

function QuotaBar({ quota }: { quota: Quota | null }) {
  if (!quota) return null
  const pct = quota.limit > 0 ? Math.min(100, Math.round((quota.used / quota.limit) * 100)) : 0
  const tight = quota.remaining <= 0
  return (
    <div className="grid gap-1.5">
      <div className="flex items-center justify-between text-xs text-muted-foreground">
        <span>已用 {quota.used} / {quota.limit}</span>
        <span>{tight ? '配额已满' : `余 ${quota.remaining}`}</span>
      </div>
      <div className="h-1.5 w-full overflow-hidden rounded-full bg-muted">
        <div className={tight ? 'h-full bg-destructive' : 'h-full bg-primary'} style={{ width: `${pct}%` }} />
      </div>
    </div>
  )
}

export default function PortalOverview() {
  useBrowserTitle('FastTunnel 云服务门户')
  const account = useAccount()
  const api = gatewayPreview ? previewApi : gatewayApi
  const tenantId = gatewayPreview ? 'preview' : account.tenant?.id ?? ''

  const [domains, setDomains] = useState<DomainRow[]>([])
  const [addresses, setAddresses] = useState<AddressRow[]>([])
  const [regionList, setRegionList] = useState<RegionInfo[]>([])
  const [operations, setOperations] = useState<OperationRow[]>([])
  const [domainQuota, setDomainQuota] = useState<Quota | null>(null)
  const [addressQuota, setAddressQuota] = useState<Quota | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState('')
  const [tick, setTick] = useState(0)

  useEffect(() => {
    if (!gatewayPreview && !tenantId) return
    const abort = new AbortController()
    let alive = true
    setLoading(true)
    setError('')
    // 域名页是门户的基本能力，始终取；TCP 只有开通的工作空间才查，避免对未授权接口打空请求。
    const showTcp = gatewayPreview || (account.tenant?.tcpEnabled ?? false)
    void (async () => {
      try {
        const [dom, addr, regs, ops] = await Promise.all([
          api.listDomains(tenantId, abort.signal),
          showTcp ? api.listAddresses(tenantId, abort.signal) : Promise.resolve({ items: [] as AddressRow[], quota: null as Quota | null }),
          showTcp ? api.regions(tenantId, abort.signal) : Promise.resolve({ items: [] as RegionInfo[] }),
          gatewayPreview ? Promise.resolve({ items: [] as OperationRow[] }) : listOperations(tenantId, undefined, abort.signal).catch(() => ({ items: [] as OperationRow[] })),
        ])
        if (!alive) return
        setDomains(dom.items)
        setDomainQuota(dom.quota)
        setAddresses(addr.items)
        setAddressQuota(addr.quota)
        setRegionList(regs.items)
        setOperations(ops.items)
      } catch (reason) {
        if (abort.signal.aborted || !alive) return
        if (reason instanceof ControlError && reason.unauthorized) return
        setError(describeError(reason) || '无法加载概览数据')
      } finally {
        if (alive) setLoading(false)
      }
    })()
    return () => { alive = false; abort.abort() }
  }, [api, tenantId, tick, account.tenant?.tcpEnabled])

  const onlineDomains = domains.filter((row) => row.usageState === 'online').length
  const onlineAddresses = addresses.filter((row) => row.usageState === 'online').length
  // 「待处理」= 需要用户动手的条目：状态需处理(needsAction) 或 自带域名待验证 DNS(pendingVerification)。
  // pendingIssuance 是平台自动签发的中间态，归到「进行中的作业」，不计入待处理，避免与作业面板口径打架。
  const attention = [
    ...domains.filter((row) => row.state === 'needsAction' || row.state === 'pendingVerification').map((row) => ({ to: `/domains/${row.id}`, kind: '域名', label: row.hostname, reason: row.needsActionReason ?? (row.state === 'pendingVerification' ? '待验证 DNS' : '需要处理') })),
    ...addresses.filter((row) => row.state === 'needsAction').map((row) => ({ to: `/tcp-addresses/${row.id}`, kind: 'TCP 地址', label: row.endpoint, reason: row.needsActionReason ?? '需要处理' })),
  ]
  const pending = attention.length
  const runningOps = operations.filter((op) => op.state === 'pending' || op.state === 'running').length

  const stats: StatItem[] = [
    { label: '域名', value: String(domains.length), hint: `${onlineDomains} 个在线`, to: '/domains' },
    { label: 'TCP 地址', value: String(addresses.length), hint: `${onlineAddresses} 个在线`, to: '/tcp-addresses' },
    { label: '待处理', value: String(pending), hint: pending ? '需要关注' : '全部正常', to: '/domains' },
    { label: '进行中的作业', value: String(runningOps), hint: '后台自动收敛' },
    { label: '可用地域', value: String(regionList.filter((r) => r.available).length), hint: regionList.length ? `共 ${regionList.length} 个` : '未开通' },
  ]

  const recentOps = operations.slice(0, 6)

  const retry = useCallback(() => setTick((value) => value + 1), [])

  return (
    <div className="grid gap-6">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="grid gap-1">
          <h2 className="text-lg font-semibold tracking-tight">概览</h2>
          <Hint>{account.tenant ? `${account.tenant.name} · 你在这里的公网入口、地址与作业的整体状态。` : '你在这里的公网入口、地址与作业的整体状态。'}</Hint>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          {account.tenant?.role === 'owner' && <Button asChild><Link to="/client">发布公网服务</Link></Button>}
          <AccountBar account={account} />
        </div>
      </div>

      {error && (
        <Alert variant="destructive">
          <AlertTriangle />
          <AlertDescription>
            <p>{error}</p>
            <Button variant="outline" size="sm" onClick={retry}>重试</Button>
          </AlertDescription>
        </Alert>
      )}

      {loading ? (
        <div className="grid gap-3 md:grid-cols-3 xl:grid-cols-5">
          {Array.from({ length: 5 }).map((_, index) => <Skeleton key={index} className="h-24 w-full" />)}
        </div>
      ) : (
        <Stats items={stats} />
      )}

      <Panel title="P2P 私网" action={<span className="flex flex-wrap gap-1"><Button variant="ghost" size="sm" asChild><Link to="/p2p">使用指南 <ArrowUpRight /></Link></Button><Button variant="ghost" size="sm" asChild><Link to="/p2p/l3">L3 组网 <ArrowUpRight /></Link></Button></span>}>
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div className="grid min-w-0 gap-2">
            <Hint>
              <Network className="mr-1 inline-block size-3.5 align-text-bottom" />
              公网入口把网站分享给外人；P2P 把自己的两台设备直接连通（SSH、远程桌面、NAS），不占域名和公网端口。默认隔离，授权后才可达。
            </Hint>
            <p className="text-xs text-muted-foreground">签发入网码 → 客户端入网 → 服务端授权 → 访客访问；另有可选 L3 虚拟网卡组网，按虚拟 IP / <span className="font-mono">.ft</span> 域名直达。</p>
          </div>
          <Badge tone={gatewayPreview || account.tenant?.p2pEnabled ? 'ok' : 'warn'}>
            {gatewayPreview || account.tenant?.p2pEnabled ? '已开通' : '未开通'}
          </Badge>
        </div>
      </Panel>

      <div className="grid gap-6 lg:grid-cols-2">
        <Panel title="配额用量" action={<Gauge className="size-4 text-muted-foreground" />}>
          <div className="grid gap-4">
            <div className="grid gap-1.5">
              <span className="text-sm font-medium">公网域名</span>
              <QuotaBar quota={domainQuota} />
            </div>
            {account.tenant?.tcpEnabled || gatewayPreview ? (
              <div className="grid gap-1.5">
                <span className="text-sm font-medium">TCP 地址</span>
                <QuotaBar quota={addressQuota} />
              </div>
            ) : (
              <Hint>该工作空间未开通 TCP 地址能力。</Hint>
            )}
          </div>
        </Panel>

        <Panel title="需要处理" action={<AlertTriangle className="size-4 text-muted-foreground" />}>
          {attention.length ? (
            <ul className="grid gap-2">
              {attention.slice(0, 6).map((row) => (
                <li key={`${row.kind}-${row.label}`}>
                  <Link to={row.to} className="flex items-center justify-between gap-3 rounded-md border px-3 py-2 text-sm transition-colors hover:border-primary/40">
                    <span className="flex min-w-0 items-center gap-2">
                      {row.kind === '域名' ? <Globe2 className="size-4 shrink-0 text-muted-foreground" /> : <Cable className="size-4 shrink-0 text-muted-foreground" />}
                      <span className="truncate font-mono text-xs">{row.label}</span>
                      <Badge tone="warn">{row.reason}</Badge>
                    </span>
                    <ArrowUpRight className="size-4 shrink-0 text-muted-foreground" />
                  </Link>
                </li>
              ))}
            </ul>
          ) : (
            <Empty>所有入口状态正常，无需处理。</Empty>
          )}
        </Panel>
      </div>

      <Panel title="近期后台作业" action={<Button variant="ghost" size="sm" asChild><Link to="/domains">查看入口 <ArrowUpRight /></Link></Button>}>
        {recentOps.length ? (
          <ul className="grid gap-2">
            {recentOps.map((op) => (
              <li key={op.id} className="flex items-center justify-between gap-3 text-sm">
                <span className="flex min-w-0 items-center gap-2">
                  <span className="truncate">{operationKindLabels[op.kind] ?? op.kind}</span>
                  <Badge tone={op.state === 'failed' ? 'err' : op.state === 'succeeded' ? 'ok' : 'info'}>{operationStateLabels[op.state] ?? op.state}</Badge>
                </span>
                <span className="shrink-0 text-xs text-muted-foreground">{op.state === 'failed' && op.lastError ? op.lastError : time(op.updatedAt)}</span>
              </li>
            ))}
          </ul>
        ) : (
          <Empty>暂无后台作业。申请域名或地址后，证书签发与 DNS 检查会在这里显示进度。</Empty>
        )}
      </Panel>
    </div>
  )
}
