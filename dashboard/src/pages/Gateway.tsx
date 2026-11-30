import { useCallback, useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { ArrowLeft, ArrowRight, Copy, Info, MoreHorizontal, Pencil, Play, Plus, RefreshCw, Search, Square, Trash2 } from 'lucide-react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { clientExecutable, ControlError, gatewayApi, gatewayPreview, idempotencyKey, listOperations, webTunnelCommand } from '@/api/gateway'
import type { AddressDetail, AddressRow, DomainDetail, DomainRow, GatewayBackend, GatewayKind, OperationRow, Quota, RegionInfo } from '@/api/gateway'
import { copyText, CopyValue } from '@/components/CopyValue'
import { Pager } from '@/components/Pager'
import { toast } from '@/components/ui'
import { Badge } from '@/components/ui/badge'
import { Alert, AlertDescription } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuSeparator, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table'
import { useAccount } from '@/components/ControlAccount'
import { platformSuffix, previewApi } from './GatewayPreview'

/**
 * 「公网网关」下的域名与 TCP 地址两页共用一套页面：
 * 资源状态（地址本身到哪一步）与使用状态（有没有端点在线）分开记录，规格要求页面同时显示两者。
 */

const pageSizes = [10, 20, 50]
type Action = 'create' | 'edit' | 'release'

interface Draft {
  hostname: string
  kind: 'platform' | 'custom'
  region: string
  description: string
}

const stateLabels: Record<string, string> = {
  pendingVerification: '待验证', pendingIssuance: '正在签发', available: '可用', reserved: '已预留',
  needsAction: '需处理', releasing: '释放中', released: '已释放',
}
const usageLabels: Record<string, string> = { unbound: '未绑定', starting: '启动中', online: '在线', offline: '离线' }
const kindLabels: Record<DomainRow['kind'], string> = { development: '开发域名', platformReserved: '平台域名', bringYourOwn: '自带域名' }
const certLabels: Record<string, string> = { pending: '待签发', issued: '已签发', deployed: '已部署', failed: '签发失败', expired: '已过期' }
const edgeLabels: Record<string, string> = { pending: '部署中', active: '在线', offline: '离线', expired: '已过期', disabled: '已停用' }
const operationKindLabels: Record<string, string> = { dns_check: '检查 DNS', issue_cert: '签发证书', renew_cert: '续期证书', release_port: '回收端口' }
const operationStateLabels: Record<string, string> = { pending: '排队中', running: '执行中', succeeded: '已完成', failed: '失败', superseded: '已被取代' }

/** 列表行归一：两页的差异收敛成 group（类型／区域）与地址形状，表格只写一条渲染路径。 */
interface Item {
  id: string
  address: string
  group: string
  groupKey: string
  state: string
  usage: string
  description: string
  needsAction: string | null
  isolationUntil: string | null
  createdAt: string
  version: number
  userManaged: boolean
  servable: boolean
}

function toItem(kind: GatewayKind, row: DomainRow | AddressRow): Item {
  if (kind === 'domains') {
    const domain = row as DomainRow
    return {
      id: domain.id, address: domain.hostname, group: kindLabels[domain.kind], groupKey: domain.kind, state: domain.state, usage: domain.usageState,
      description: domain.description, needsAction: domain.needsActionReason, isolationUntil: domain.isolationUntil, createdAt: domain.createdAt,
      version: domain.version, userManaged: domain.userManaged, servable: domain.servable,
    }
  }
  const address = row as AddressRow
  return {
    id: address.id, address: address.endpoint, group: address.region || '未标注区域', groupKey: address.region, state: address.state, usage: address.usageState,
    description: address.description, needsAction: address.needsActionReason, isolationUntil: address.isolationUntil, createdAt: address.createdAt,
    version: address.version, userManaged: true, servable: address.state === 'reserved',
  }
}

function StateBadge({ state }: { state: string }) {
  return <Badge variant={state === 'available' || state === 'reserved' ? 'secondary' : state === 'needsAction' || state === 'released' ? 'destructive' : 'outline'}>{stateLabels[state] ?? state}</Badge>
}

function UsageBadge({ state }: { state: string }) {
  return <Badge variant={state === 'online' ? 'default' : 'outline'}>{usageLabels[state] ?? state}</Badge>
}

function day(value: string): string {
  return new Date(value).toLocaleDateString('zh-CN')
}

function time(value: string | null): string {
  return value ? new Date(value).toLocaleString('zh-CN', { hour12: false }) : '—'
}

export default function Gateway({ kind }: { kind: GatewayKind }) {
  const { id } = useParams()
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  const account = useAccount()
  const domains = kind === 'domains'
  const api: GatewayBackend = gatewayPreview ? previewApi : gatewayApi
  const tenantId = gatewayPreview ? 'preview' : account.tenant?.id ?? ''
  // 规格 §4：所有者与管理员才能创建／编辑／释放，成员只读并把地址用于启动端点。
  const canManage = gatewayPreview || account.tenant === null || account.tenant.role === 'owner' || account.tenant.role === 'admin'

  const [items, setItems] = useState<Item[]>([])
  const [quota, setQuota] = useState<Quota | null>(null)
  const [regions, setRegions] = useState<RegionInfo[]>([])
  const [domain, setDomain] = useState<DomainDetail | null>(null)
  const [address, setAddress] = useState<AddressDetail | null>(null)
  const [operations, setOperations] = useState<OperationRow[]>([])
  const [loading, setLoading] = useState(true)
  const [notice, setNotice] = useState<{ message: string; hint: string } | null>(null)
  const [refresh, setRefresh] = useState(0)
  const [busy, setBusy] = useState('')
  const [action, setAction] = useState<Action>()
  // 行内触发的编辑/释放把目标行记在这里：详情页操作走 URL 里的 id，列表行操作不用跳页。
  const [rowTarget, setRowTarget] = useState<Item>()
  const search = useRef<HTMLInputElement>(null)
  const root = `/${kind}`
  const title = domains ? '域名' : 'TCP 地址'
  const groupLabel = domains ? '类型' : '区域'

  const load = useCallback((signal: AbortSignal, background = false) => {
    if (!gatewayPreview && !tenantId) return
    if (!background) {
      setLoading(true)
      setNotice(null)
    }
    const pending: Promise<unknown>[] = [
      domains ? api.listDomains(tenantId, signal) : api.listAddresses(tenantId, signal),
      id ? (domains ? api.domainDetail(tenantId, id, signal) : api.addressDetail(tenantId, id, signal)) : Promise.resolve(null),
      domains ? Promise.resolve(null) : api.regions(tenantId, signal).catch(() => ({ items: [] as RegionInfo[] })),
    ]
    Promise.all(pending).then(([list, one, regionList]) => {
      if (signal.aborted) return
      const rows = (list as { items: (DomainRow | AddressRow)[]; quota: Quota }).items
      setItems(rows.map((row) => toItem(kind, row)))
      setQuota((list as { quota: Quota }).quota)
      if (!domains) setRegions((regionList as { items: RegionInfo[] }).items)
      setDomain(one && domains ? one as DomainDetail : null)
      setAddress(one && !domains ? one as AddressDetail : null)
      const target = one && 'domain' in (one as DomainDetail) ? (one as DomainDetail).domain.id : one && 'address' in (one as AddressDetail) ? (one as AddressDetail).address.id : ''
      return target && !gatewayPreview ? listOperations(tenantId, undefined, signal).then((value) => !signal.aborted && setOperations(value.items.filter((row) => row.targetId === target))) : setOperations([])
    }).catch((reason: Error) => {
      if (signal.aborted || background) return
      setNotice({ message: reason instanceof ControlError ? reason.message : `读取${title}失败`, hint: reason instanceof ControlError ? reason.hint : '' })
    }).finally(() => {
      if (!signal.aborted && !background) setLoading(false)
    })
  }, [api, domains, id, kind, tenantId, title])

  useEffect(() => {
    const abort = new AbortController()
    load(abort.signal)
    return () => abort.abort()
  }, [load, refresh])

  // 已分配的地址也会在客户端接入后上线。后台刷新保留当前详情和本地端口输入。
  const inflight = items.some((item) => item.state === 'pendingIssuance' || item.usage === 'starting')
    || operations.some((row) => row.state === 'running' || (row.state === 'pending' && !row.nextAttemptAt))
  useEffect(() => {
    if (gatewayPreview || !tenantId || loading || notice || action || busy) return
    let request: AbortController | undefined
    const timer = setInterval(() => {
      if (document.hidden) return
      request?.abort()
      request = new AbortController()
      load(request.signal, true)
    }, inflight ? 5000 : 15000)
    return () => {
      request?.abort()
      clearInterval(timer)
    }
  }, [action, busy, inflight, load, loading, notice, tenantId])

  useEffect(() => {
    function focusSearch(event: KeyboardEvent) {
      const target = event.target as HTMLElement | null
      if (event.key === '/' && !target?.closest('input, textarea, select, [contenteditable], [role=dialog], [role=combobox], [role=listbox]') && search.current) {
        event.preventDefault()
        search.current.focus()
      }
    }
    window.addEventListener('keydown', focusSearch)
    return () => window.removeEventListener('keydown', focusSearch)
  }, [])

  function filter(name: string, value: string) {
    const next = new URLSearchParams(params)
    if (value) next.set(name, value)
    else next.delete(name)
    if (name !== 'page') next.delete('page')
    setParams(next, { replace: true })
  }

  function failed(actionName: string, reason: unknown) {
    const error = reason instanceof ControlError ? reason : null
    if (error?.unauthorized) {
      toast('控制面会话已失效，请重新登录')
      setRefresh((value) => value + 1)
      return
    }
    const message = reason instanceof Error ? reason.message : `${actionName}失败`
    setNotice({ message, hint: error?.hint ?? '' })
    toast(message)
    setRefresh((value) => value + 1)
  }

  async function submit(draft: Draft) {
    const type = action
    if (!type) return
    const targetId = rowTarget?.id ?? id
    if (!targetId) return
    setBusy(type)
    try {
      if (type === 'create') {
        if (domains) await api.createDomain(tenantId, { hostname: draft.hostname, kind: draft.kind, description: draft.description }, idempotencyKey('domain.create'))
        else await api.createAddress(tenantId, { region: draft.region, description: draft.description }, idempotencyKey('address.create'))
        toast(domains ? '已提交域名申请' : '已预留地址')
      } else if (type === 'edit') {
        const version = items.find((row) => row.id === targetId)?.version ?? 0
        if (domains) await api.patchDomain(tenantId, targetId, draft.description, version)
        else await api.patchAddress(tenantId, targetId, draft.description, version)
        toast('已保存')
      } else {
        if (domains) await api.releaseDomain(tenantId, targetId)
        else await api.releaseAddress(tenantId, targetId)
        toast('已提交释放请求，端口与证书在隔离期结束后回收')
        // 只有从详情页发起的释放才跳回列表；列表行内释放留在原地看状态变化。
        if (!gatewayPreview && !rowTarget) navigate(root)
      }
      setAction(undefined)
      setRowTarget(undefined)
      setRefresh((value) => value + 1)
    } catch (reason) {
      // 弹窗保持打开并保留输入：名称冲突、配额用尽都要在同一处直接改。
      const error = reason instanceof ControlError ? reason : null
      throw new Error(reason instanceof Error ? `${reason.message}${error?.hint ? `\n${error.hint}` : ''}` : '操作失败')
    } finally {
      setBusy('')
    }
  }

  async function checkDns() {
    setBusy('dns')
    try {
      const result = await api.checkDns(tenantId, id!)
      toast(gatewayPreview ? result.message : '已提交 DNS 检查，稍后自动刷新结果')
      setRefresh((value) => value + 1)
    } catch (reason) {
      failed('DNS 检查', reason)
    } finally {
      setBusy('')
    }
  }

  async function toggleEdge(edgeId: string, stop: boolean) {
    setBusy(edgeId)
    try {
      if (stop) await api.stopEdge(tenantId, edgeId)
      else await api.startEdge(tenantId, edgeId)
      toast(stop ? '已停用端点，地址仍然保留' : '已重新启动端点')
      setRefresh((value) => value + 1)
    } catch (reason) {
      failed(stop ? '停用端点' : '启动端点', reason)
    } finally {
      setBusy('')
    }
  }

  const selected = id ? items.find((item) => item.id === id) : undefined
  const query = params.get('q') ?? ''
  const stateFilter = params.get('state') ?? ''
  const groupFilter = params.get('group') ?? ''
  const requestedPageSize = Number(params.get('size'))
  const pageSize = pageSizes.includes(requestedPageSize) ? requestedPageSize : pageSizes[0]
  const filtered = items.filter((item) =>
    (!stateFilter || item.state === stateFilter) &&
    (!groupFilter || item.groupKey === groupFilter) &&
    `${item.address} ${item.description} ${item.id} ${item.group}`.toLowerCase().includes(query.trim().toLowerCase()),
  ).sort((a, b) => b.createdAt.localeCompare(a.createdAt))
  const pages = Math.max(1, Math.ceil(filtered.length / pageSize))
  const page = Math.min(Math.max(1, Number.parseInt(params.get('page') ?? '', 10) || 1), pages)
  const states = domains ? ['pendingVerification', 'pendingIssuance', 'available', 'needsAction', 'releasing'] : ['reserved', 'needsAction', 'releasing']
  const groups = domains ? Object.entries(kindLabels) : regions.map((region) => [region.region, `${region.region}（剩余 ${region.portsFree} 个端口）`] as [string, string])

  return <section className="flex min-w-0 flex-col gap-4">
    <div className="mb-3 min-w-0 space-y-3 border-b pb-5 sm:pb-6">
      <h1 className="break-anywhere text-2xl font-semibold tracking-tight md:text-3xl">{selected?.address ?? title}</h1>
      <p className="max-w-2xl text-sm leading-relaxed text-muted-foreground">{domains ? '为本地 Web 服务分配可长期使用的公网域名，并管理 DNS 和 HTTPS。' : '预留固定的公网主机名和端口，供 TCP 隧道重复使用。'}</p>
      {!id && quota && <p className="text-sm text-muted-foreground">配额 {quota.used}/{quota.limit}，还可新增 {quota.remaining} 个{quota.remaining === 0 ? '。释放不用的地址或联系运营提高配额。' : '。'}</p>}
      {selected && <div className="flex flex-wrap items-center gap-2 pt-1"><StateBadge state={selected.state} /><UsageBadge state={selected.usage} />{selected.needsAction && <span className="text-sm text-destructive">{selected.needsAction}</span>}</div>}
    </div>

    {!domains && account.tenant && !account.tenant.tcpEnabled && <Alert><Info /><AlertDescription>TCP 地址未开放。</AlertDescription></Alert>}
    {!canManage && <Alert><Info /><AlertDescription>你在该工作空间是成员角色，只能查看地址并用于启动端点；创建、编辑与释放需要所有者或管理员。</AlertDescription></Alert>}
    {loading && <p className="text-sm text-muted-foreground" role="status">正在加载{title}…</p>}
    {!loading && notice && <Alert variant="destructive"><Info /><AlertDescription><p>{notice.message}</p>{notice.hint && <p className="text-muted-foreground">{notice.hint}</p>}<Button variant="outline" onClick={() => setRefresh((value) => value + 1)}><RefreshCw />重试</Button></AlertDescription></Alert>}
    {!loading && !notice && id && !selected && <Alert><Info /><AlertDescription>资源不存在或已释放。<Button asChild variant="outline"><Link to={root}>返回列表</Link></Button></AlertDescription></Alert>}
    {!loading && !notice && selected && id && <Detail
      domains={domains}
      item={selected}
      domain={domain}
      address={address}
      operations={operations}
      busy={busy}
      inflight={inflight}
      canManage={canManage}
      onCheck={() => void checkDns()}
      onToggleEdge={toggleEdge}
      onAction={(type) => { setRowTarget(undefined); setAction(type) }}
      onReload={() => setRefresh((value) => value + 1)}
    />}
    {!loading && !notice && !id && <>
      <div className="flex flex-wrap items-center gap-2">
        <div className="relative min-w-0 basis-full sm:flex-1">
          <Search className="pointer-events-none absolute top-2.5 left-3 size-4 text-muted-foreground" />
          <Input ref={search} className="pr-9 pl-9" aria-label={`搜索${title}`} aria-keyshortcuts="/" placeholder={`搜索${title}、说明或 ID`} value={query} onChange={(event) => filter('q', event.target.value)} />
          <kbd aria-hidden className="pointer-events-none absolute inset-y-0 right-2 my-auto hidden h-5 min-w-5 place-items-center rounded bg-muted text-xs text-muted-foreground sm:grid">/</kbd>
        </div>
        <Select value={groupFilter || 'all'} onValueChange={(value) => filter('group', value === 'all' ? '' : value)}>
          <SelectTrigger aria-label={`筛选${groupLabel}`}><SelectValue /></SelectTrigger>
          <SelectContent><SelectItem value="all">{domains ? '所有类型' : '所有区域'}</SelectItem>{groups.map(([value, label]) => <SelectItem key={value} value={value}>{label}</SelectItem>)}</SelectContent>
        </Select>
        <Select value={stateFilter || 'all'} onValueChange={(value) => filter('state', value === 'all' ? '' : value)}>
          <SelectTrigger aria-label="筛选状态"><SelectValue /></SelectTrigger>
          <SelectContent><SelectItem value="all">所有状态</SelectItem>{states.map((value) => <SelectItem key={value} value={value}>{stateLabels[value]}</SelectItem>)}</SelectContent>
        </Select>
        <Button className="ml-auto bg-indigo-600 text-white hover:bg-indigo-700 dark:bg-indigo-400 dark:text-indigo-950 dark:hover:bg-indigo-300" disabled={!canManage} title={canManage ? undefined : '仅工作空间所有者与管理员可创建'} onClick={() => setAction('create')}><Plus />{domains ? '新建域名' : '预留 TCP 地址'}</Button>
      </div>
      {!domains && !regions.some((region) => region.available) && items.length === 0 && <Alert><Info /><AlertDescription>{regions.length === 0
        ? '当前没有可承接固定地址的节点。单节点部署请在控制面启用 SingleNode 并配置端口池；多节点部署请先注册节点。'
        : '端口池已用尽。可释放不再使用的地址，或联系运营扩容。'}</AlertDescription></Alert>}
      <div className="min-w-0 overflow-hidden rounded-xl border"><Table className="[&_td]:px-4 [&_th]:px-4">
        <TableHeader className="bg-muted/60 [&_th]:h-11 [&_th]:text-muted-foreground"><TableRow><TableHead>{title}</TableHead><TableHead>{groupLabel}</TableHead><TableHead>说明</TableHead><TableHead>资源状态</TableHead><TableHead>使用状态</TableHead><TableHead>创建日期</TableHead><TableHead className="w-px"><span className="sr-only">操作</span></TableHead></TableRow></TableHeader>
        <TableBody>
          {filtered.slice((page - 1) * pageSize, page * pageSize).map((item) => <TableRow key={item.id}>
            <TableCell><div className="flex items-center gap-2"><Link className="inline-flex items-center gap-1 font-mono text-xs text-indigo-700 hover:underline dark:text-indigo-300" to={`${root}/${item.id}`}>{item.address}</Link>{domains && item.groupKey === 'development' && <Badge variant="secondary">默认</Badge>}</div></TableCell>
            <TableCell className="text-muted-foreground">{item.group}</TableCell>
            <TableCell className="text-muted-foreground">{item.description || '—'}</TableCell>
            <TableCell><div className="flex items-center gap-2"><StateBadge state={item.state} />{item.needsAction && <span className="text-xs text-destructive">{item.needsAction}</span>}</div></TableCell>
            <TableCell><UsageBadge state={item.usage} /></TableCell>
            <TableCell className="text-muted-foreground">{day(item.createdAt)}</TableCell>
            <TableCell>
              <DropdownMenu>
                <DropdownMenuTrigger asChild><Button variant="outline" size="icon-sm" aria-label={`${item.address} 的操作`}><MoreHorizontal /></Button></DropdownMenuTrigger>
                <DropdownMenuContent align="end">
                  <DropdownMenuItem onSelect={() => void copyText(item.address)}><Copy />复制地址</DropdownMenuItem>
                  {canManage && item.userManaged && <>
                    <DropdownMenuItem onSelect={() => { navigate(`${root}/${item.id}`); setRowTarget(undefined); setAction('edit') }}><Pencil />编辑说明</DropdownMenuItem>
                    <DropdownMenuSeparator />
                    <DropdownMenuItem variant="destructive" disabled={item.usage === 'online' || item.usage === 'starting' || item.state === 'releasing' || item.state === 'released'} onSelect={() => { setRowTarget(item); setAction('release') }}>
                      <Trash2 />{domains ? '释放域名' : '释放地址'}{(item.usage === 'online' || item.usage === 'starting') && '（端点使用中）'}
                    </DropdownMenuItem>
                  </>}
                </DropdownMenuContent>
              </DropdownMenu>
            </TableCell>
          </TableRow>)}
          {!filtered.length && <TableRow><TableCell colSpan={7} className="h-24 text-center text-muted-foreground">{items.length ? '没有符合筛选条件的资源。' : `还没有${title}。`}</TableCell></TableRow>}
        </TableBody>
      </Table></div>
      <Pager page={page} pages={pages} shown={filtered.length} total={items.length} onPage={(value) => filter('page', String(value))} controls={
        <Select value={String(pageSize)} onValueChange={(value) => filter('size', value === String(pageSizes[0]) ? '' : value)}>
          <SelectTrigger size="sm" aria-label="每页条数"><SelectValue /></SelectTrigger>
          <SelectContent>{pageSizes.map((size) => <SelectItem key={size} value={String(size)}>每页 {size} 条</SelectItem>)}</SelectContent>
        </Select>
      } />
    </>}
    <Dialog open={Boolean(action)} onOpenChange={(open) => { if (!open) { setAction(undefined); setRowTarget(undefined) } }}>
      {action && <GatewayDialog key={`${action}:${rowTarget?.id ?? id ?? 'new'}`} domains={domains} type={action} item={rowTarget ?? selected} quota={quota} regions={regions} busy={busy === action} onSubmit={submit} onCancel={() => { setAction(undefined); setRowTarget(undefined) }} />}
    </Dialog>
  </section>
}

function Detail({ domains, item, domain, address, operations, busy, inflight, canManage, onCheck, onToggleEdge, onAction, onReload }: {
  domains: boolean
  item: Item
  domain: DomainDetail | null
  address: AddressDetail | null
  operations: OperationRow[]
  busy: string
  inflight: boolean
  canManage: boolean
  onCheck: () => void
  onToggleEdge: (edgeId: string, stop: boolean) => void
  onAction: (type: Action) => void
  onReload: () => void
}) {
  const [port, setPort] = useState(domains ? '8080' : '5432')
  const validPort = /^\d{1,5}$/.test(port) && Number(port) > 0 && Number(port) <= 65535
  const command = domains
    ? webTunnelCommand(port, item.address, item.groupKey === 'bringYourOwn')
    : `${clientExecutable()} tcp ${address?.address.port ?? item.address.split(':').at(-1)}:${port}`
  const live = item.usage === 'online' || item.usage === 'starting'
  const released = item.state === 'releasing' || item.state === 'released'
  const edges = domain?.edges ?? address?.edges ?? []
  const dns = domain?.domain
  const certificate = domain?.certificate
  const pendingOps = operations.filter((row) => row.state === 'pending' || row.state === 'running' || row.state === 'failed')

  return <div className="flex min-w-0 flex-col gap-4">
    <div className="flex flex-wrap items-center gap-2">
      <Button asChild variant="ghost"><Link to={`/${domains ? 'domains' : 'tcp-addresses'}`}><ArrowLeft />返回</Link></Button>
      <Button variant="outline" size="sm" onClick={onReload}><RefreshCw />刷新</Button>
      {inflight && <span className="text-sm text-muted-foreground" role="status">后台正在处理，页面每 5 秒自动刷新…</span>}
    </div>
    <div className="grid min-w-0 gap-4 lg:grid-cols-2">
      <Card className="min-w-0">
        <CardHeader>
          <div className="flex items-center justify-between gap-2"><CardTitle>连接方式</CardTitle><div className="flex gap-2"><StateBadge state={item.state} /><UsageBadge state={item.usage} /></div></div>
          <CardDescription>{item.description || '暂无说明'}</CardDescription>
        </CardHeader>
        <CardContent className="grid gap-3">
          <CopyValue label="复制地址" value={item.address} />
          <div className="grid gap-2"><Label htmlFor="gateway-port">本地端口</Label><Input id="gateway-port" className="w-28" inputMode="numeric" value={port} onChange={(event) => setPort(event.target.value)} /></div>
          {validPort ? <CopyValue label="复制启动命令" value={command} disabled={!item.servable && !(domains && item.groupKey !== 'bringYourOwn' && item.state === 'pendingIssuance')} /> : <p className="text-sm text-destructive">请输入 1–65535 之间的端口。</p>}
          <Link to="/client" className="text-sm underline underline-offset-4">先登录客户端</Link>
          {!item.servable && !released && <p className="text-sm text-muted-foreground">该地址现在还不能对外提供服务，请先处理下方列出的原因。</p>}
          <p className="text-sm text-muted-foreground">「可用」指地址已分配，「在线」指有设备正在转发；停止代理后地址仍然保留。</p>
          {item.needsAction && <p className="text-sm text-destructive">{item.needsAction}</p>}
        </CardContent>
      </Card>

      <Card className="min-w-0">
        <CardHeader><CardTitle>{domains ? 'DNS 设置' : '地址分配'}</CardTitle></CardHeader>
        <CardContent className="grid gap-3">
          {domains && dns && dns.kind === 'bringYourOwn' && <>
            <ol className="grid gap-1 text-sm">
              <li className={dns.state === 'pendingVerification' ? 'font-medium' : 'text-muted-foreground'}>1 · 等待 DNS{dns.cnameCheckedAt ? `（最近检查 ${time(dns.cnameCheckedAt)}）` : ''}</li>
              <li className={dns.state === 'pendingIssuance' ? 'font-medium' : 'text-muted-foreground'}>2 · 正在签发证书</li>
              <li className={dns.state === 'available' ? 'font-medium' : 'text-muted-foreground'}>3 · 可用</li>
            </ol>
            <span className="text-sm font-medium">CNAME 主机名</span><CopyValue label="复制 CNAME 主机名" value={dns.hostname} />
            <span className="text-sm font-medium">CNAME 记录值</span><CopyValue label="复制 CNAME 记录值" value={dns.cnameTarget ?? '—'} disabled={!dns.cnameTarget} />
            {dns.lastDnsError && <p className="text-sm text-destructive">{dns.lastDnsError}</p>}
            <Button className="justify-self-start" variant="outline" disabled={busy === 'dns' || released} onClick={onCheck}><RefreshCw />{busy === 'dns' ? '检查中…' : '检查 DNS'}</Button>
            <p className="text-sm text-muted-foreground">记录生效后再点一次检查，证书由平台自动签发并分发到边缘。</p>
          </>}
          {domains && dns && dns.kind !== 'bringYourOwn' && <>
            <p className="text-sm text-muted-foreground">平台托管域名：DNS 与 TLS 由 FastTunnel 维护，无需配置记录。</p>
            {dns.httpsUrl && <CopyValue label="复制 HTTPS 地址" value={dns.httpsUrl} disabled={!dns.servable} />}
            {!dns.userManaged && <p className="text-sm text-muted-foreground">开发域名由系统分配，不能改名，也不支持手动释放。</p>}
          </>}
          {!domains && address && <>
            <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm">
              <dt className="text-muted-foreground">区域</dt><dd>{address.address.region || '未标注区域'}</dd>
              <dt className="text-muted-foreground">主机名</dt><dd className="break-anywhere font-mono text-xs">{address.address.hostname}</dd>
              <dt className="text-muted-foreground">端口</dt><dd>{address.address.port}</dd>
              <dt className="text-muted-foreground">监听域</dt><dd className="break-anywhere font-mono text-xs">{address.address.listenDomain}</dd>
            </dl>
            <p className="text-sm text-muted-foreground">主机名与端口固定不变，解析到的节点 IP 可随平台配置调整。</p>
          </>}
          {released && <p className="text-sm text-muted-foreground">{item.state === 'releasing' ? `正在释放：隔离期至 ${time(item.isolationUntil)}，期间该地址不会被分配给其它工作空间。` : '已释放，无法找回原地址。'}</p>}
          <div className="flex flex-wrap gap-2">
            <Button variant="outline" disabled={!canManage || !item.userManaged || released} onClick={() => onAction('edit')}>编辑说明</Button>
            <Button variant="destructive" disabled={!canManage || !item.userManaged || live || released} onClick={() => onAction('release')}>释放{domains ? '域名' : '地址'}</Button>
            {live && <p className="text-sm text-muted-foreground">仍有端点在使用，先停用端点才能释放。</p>}
          </div>
        </CardContent>
      </Card>

      <Card className="min-w-0">
        <CardHeader><CardTitle>关联端点</CardTitle></CardHeader>
        <CardContent className="grid gap-3">
          {edges.length ? edges.map((edge) => <div key={edge.id} className="flex flex-wrap items-center justify-between gap-2 rounded-md border bg-muted/30 px-3 py-2">
            <div className="min-w-0 grid gap-0.5">
              <span className="flex items-center gap-2 text-sm font-medium">{edge.name || edge.id}<Badge variant={edge.state === 'active' ? 'secondary' : 'outline'}>{edgeLabels[edge.state] ?? edge.state}</Badge>{edge.desiredState === 'stopped' && <Badge variant="outline">已停止</Badge>}</span>
              <span className="font-mono text-xs text-muted-foreground">设备 {edge.deviceId} · 节点 {edge.nodeId ?? '未分配'} · {edge.protocol}</span>
            </div>
            <div className="flex items-center gap-1">
              {edge.desiredState === 'running' ? <Button variant="outline" size="sm" disabled={busy === edge.id} onClick={() => onToggleEdge(edge.id, true)}><Square />停止</Button> : <Button variant="outline" size="sm" disabled={busy === edge.id} onClick={() => onToggleEdge(edge.id, false)}><Play />启动</Button>}
              <Button asChild variant="ghost" size="sm"><Link to="/admin/tunnels">隧道映射 <ArrowRight /></Link></Button>
            </div>
          </div>) : <p className="text-sm text-muted-foreground">当前没有端点绑定该地址。运行上方命令即可绑定。</p>}
          <p className="text-sm text-muted-foreground">端点使用设备已授权的凭据，命令中不含明文密钥。</p>
        </CardContent>
      </Card>

      <Card className="min-w-0">
        <CardHeader><CardTitle>{domains ? 'TLS 证书' : '端口回收'}</CardTitle></CardHeader>
        <CardContent className="grid gap-3">
          {domains && certificate && <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm">
            <dt className="text-muted-foreground">状态</dt><dd><Badge variant={certificate.state === 'deployed' ? 'secondary' : certificate.state === 'failed' || certificate.state === 'expired' ? 'destructive' : 'outline'}>{certLabels[certificate.state] ?? certificate.state}</Badge></dd>
            <dt className="text-muted-foreground">颁发者</dt><dd>{certificate.issuer || '平台'}</dd>
            <dt className="text-muted-foreground">有效期</dt><dd>{day(certificate.notBefore)} – {day(certificate.notAfter)}</dd>
            <dt className="text-muted-foreground">已分发</dt><dd>{time(certificate.deployedAt)}</dd>
            <dt className="text-muted-foreground">下次续期</dt><dd>{time(certificate.nextRenewAt)}</dd>
            {certificate.lastError && <><dt className="text-muted-foreground">最近错误</dt><dd className="break-anywhere text-destructive">{certificate.lastError}</dd></>}
          </dl>}
          {domains && !certificate && <p className="text-sm text-muted-foreground">{dns?.state === 'pendingVerification' ? '域名验证通过后自动签发证书。' : '尚未关联证书，暂不能对外提供 HTTPS。'}</p>}
          {!domains && address && <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm">
            <dt className="text-muted-foreground">隔离期</dt><dd>{address.address.isolationUntil ? time(address.address.isolationUntil) : '未进入释放流程'}</dd>
            <dt className="text-muted-foreground">释放时间</dt><dd>{time(address.address.releasedAt)}</dd>
          </dl>}
          {!domains && <p className="text-sm text-muted-foreground">端口在隔离期结束并与节点确认后才回到平台池，避免旧仿冒接管流量。</p>}
          {pendingOps.length > 0 && <>
            <h2 className="text-sm font-semibold">后台任务</h2>
            <ul className="grid gap-1 text-sm text-muted-foreground">
              {pendingOps.slice(0, 5).map((row) => <li key={row.id} className="flex flex-wrap items-center gap-2">
                <Badge variant={row.state === 'failed' ? 'destructive' : 'outline'}>{operationStateLabels[row.state] ?? row.state}</Badge>
                <span>{operationKindLabels[row.kind] ?? row.kind}</span>
                <span>第 {row.attempts}/{row.maxAttempts} 次</span>
                {row.nextAttemptAt && <span>下次 {time(row.nextAttemptAt)}</span>}
                {row.lastError && <span className="break-anywhere text-destructive">{row.lastError}</span>}
              </li>)}
            </ul>
          </>}
        </CardContent>
      </Card>
    </div>
  </div>
}

function GatewayDialog({ domains, type, item, quota, regions, busy, onSubmit, onCancel }: {
  domains: boolean
  type: Action
  item?: Item
  quota: Quota | null
  regions: RegionInfo[]
  busy: boolean
  onSubmit: (draft: Draft) => Promise<void>
  onCancel: () => void
}) {
  const [kindChoice, setKindChoice] = useState<'platform' | 'custom'>('platform')
  const [name, setName] = useState('')
  const [region, setRegion] = useState(regions.find((row) => row.available)?.region ?? regions[0]?.region ?? '')
  const [description, setDescription] = useState(item?.description ?? '')
  const [error, setError] = useState('')
  const heading = type === 'create' ? (domains ? '新建域名' : '预留 TCP 地址') : type === 'edit' ? '编辑说明' : `释放${domains ? '域名' : '地址'}`
  const noCapacity = !domains && type === 'create' && !regions.some((row) => row.available)
  const singleRegion = !domains && regions.length === 1 ? regions[0] : null

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const draft: Draft = { hostname: name.trim().toLowerCase().replace(/\.$/, ''), kind: kindChoice, region, description: description.trim() }
    if (type === 'create' && domains) {
      const pattern = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/
      const labels = draft.hostname.split('.')
      if (draft.hostname.length > 253 || !labels.every((part) => pattern.test(part)) || (kindChoice === 'custom' ? labels.length < 2 || !/[a-z]/.test(labels.at(-1)!) : labels.length !== 1)) {
        setError(kindChoice === 'platform' ? '请输入有效的平台子域名，例如 my-app。' : '请输入有效的完整域名，例如 api.example.org。')
        return
      }
    }
    setError('')
    try {
      await onSubmit(draft)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '操作失败')
    }
  }

  return <DialogContent showCloseButton={!busy} onEscapeKeyDown={(event) => { if (busy) event.preventDefault() }} onInteractOutside={(event) => { if (busy) event.preventDefault() }}>
    <DialogHeader><DialogTitle>{heading}</DialogTitle><DialogDescription>
      {type === 'release' ? `释放 ${item?.address} 后无法找回原地址；隔离期内该地址也不会再分配给其它工作空间。`
        : type === 'edit' ? '修改列表中用于识别该资源的说明。'
        : domains ? '选择由平台托管的名称，或接入你拥有的子域名。'
        : noCapacity ? '当前没有可承接固定地址的节点。单节点部署请在控制面配置 SingleNode 的端口池；多节点部署请联系运营。'
        : singleRegion ? '单节点部署会从内置端口池分配一个固定主机名和端口。'
        : '平台会从所选区域的端口池分配一个固定主机名和端口。'}
    </DialogDescription></DialogHeader>
    <form className="grid gap-4" onSubmit={submit}>
      {type === 'create' && domains && <>
        <div className="grid gap-2"><Label htmlFor="gateway-domain-type">域名类型</Label><Select value={kindChoice} onValueChange={(value) => { setKindChoice(value === 'custom' ? 'custom' : 'platform'); setError('') }}><SelectTrigger id="gateway-domain-type" className="w-full"><SelectValue /></SelectTrigger><SelectContent><SelectItem value="platform">预留平台域名</SelectItem><SelectItem value="custom">添加自带域名</SelectItem></SelectContent></Select></div>
        <div className="grid gap-2"><Label htmlFor="gateway-name">域名</Label><div className="flex items-center gap-2"><Input id="gateway-name" value={name} onChange={(event) => setName(event.target.value)} placeholder={kindChoice === 'platform' ? 'my-app' : 'api.example.org'} required />{gatewayPreview && kindChoice === 'platform' && <span className="shrink-0 font-mono text-xs text-muted-foreground">{platformSuffix}</span>}</div></div>
      </>}
      {type === 'create' && !domains && <div className="grid gap-2"><Label htmlFor="gateway-region">{singleRegion ? '单节点' : '区域'}</Label>
        {singleRegion
          ? <Input id="gateway-region" value={`${singleRegion.region} · 剩余 ${singleRegion.portsFree}/${singleRegion.portsTotal} 端口`} readOnly />
          : regions.length ? <Select value={region} onValueChange={setRegion} disabled={noCapacity}><SelectTrigger id="gateway-region" className="w-full"><SelectValue placeholder="选择区域" /></SelectTrigger><SelectContent>{regions.map((row) => <SelectItem key={row.region} value={row.region} disabled={!row.available}>{row.region} · 剩余 {row.portsFree}/{row.portsTotal} 端口{row.nodes > 1 ? ` · ${row.nodes} 个节点` : ''}</SelectItem>)}</SelectContent></Select>
          : <Input id="gateway-region" value="暂无可承接的节点" readOnly />}
        <p className="text-sm text-muted-foreground">{singleRegion ? '当前只有一个承载节点，不需要选择区域。'
          : regions.length ? '区域由可承接的节点决定；单区域也会显示可用性。'
          : '单节点部署需在控制面启用 SingleNode 并配置端口池；多节点部署需先注册节点。'}</p>
      </div>}
      {type !== 'release' && <div className="grid gap-2"><Label htmlFor="gateway-description">说明（可选）</Label><Input id="gateway-description" maxLength={160} value={description} onChange={(event) => setDescription(event.target.value)} /></div>}
      {type === 'create' && quota && <p className="text-sm text-muted-foreground">配额 {quota.used}/{quota.limit}，本次占用 1 个{quota.remaining === 0 ? '；已用满，提交会被拒绝' : ''}。</p>}
      {error && <p className="whitespace-pre-line text-sm text-destructive" role="alert">{error}</p>}
      <DialogFooter>
        <Button variant="outline" type="button" disabled={busy} onClick={onCancel}>取消</Button>
        <Button variant={type === 'release' ? 'destructive' : 'default'} type="submit" disabled={busy || noCapacity}>{busy ? '正在提交…' : type === 'release' ? '确认释放' : type === 'edit' ? '保存' : domains ? '创建域名' : '预留地址'}</Button>
      </DialogFooter>
    </form>
  </DialogContent>
}
