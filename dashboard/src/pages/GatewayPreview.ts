import type { AddressDetail, AddressRow, DeviceRow, DomainDetail, DomainRow, EdgeRef, GatewayBackend, Quota, RegionInfo, UsageState } from '@/api/gateway'

/**
 * 预览后端：没有控制面时只在浏览器里演一遍两页的状态流转，供设计评审。
 * 形状必须与真实接口逐字一致，否则页面上线即坏。
 */

/** 预览用的平台后缀，真实环境由控制面节点配置决定，页面只把它当占位符显示。 */
export const platformSuffix = '.ft.example.net'

const key = (kind: string) => `fasttunnel.gateway.preview.${kind}`
const stamp = '2026-11-20T09:00:00Z'
/** 预览的假端口池起点，只为把地址形状与区域可用性撑起来。 */
const portPoolStart = 23000

const domainSeed: DomainRow[] = [
  {
    id: 'dom_dev', hostname: `silver-bridge${platformSuffix}`, kind: 'development', state: 'available', usageState: 'online',
    servable: true, userManaged: false, cnameTarget: null, cnameRequestedAt: null, cnameCheckedAt: null, lastDnsError: null,
    certificateId: 'cert_dev', needsActionReason: null, description: '工作空间默认开发域名', httpsUrl: `https://silver-bridge${platformSuffix}`,
    isolationUntil: null, releasedAt: null, createdAt: stamp, updatedAt: stamp, version: 3,
  },
  {
    id: 'dom_lab', hostname: `webhook-lab${platformSuffix}`, kind: 'platformReserved', state: 'available', usageState: 'unbound',
    servable: true, userManaged: true, cnameTarget: null, cnameRequestedAt: null, cnameCheckedAt: null, lastDnsError: null,
    certificateId: 'cert_lab', needsActionReason: null, description: 'Webhook 联调', httpsUrl: `https://webhook-lab${platformSuffix}`,
    isolationUntil: null, releasedAt: null, createdAt: stamp, updatedAt: stamp, version: 1,
  },
  {
    id: 'dom_api', hostname: 'api.example.org', kind: 'bringYourOwn', state: 'pendingVerification', usageState: 'unbound',
    servable: false, userManaged: true, cnameTarget: '9f3a1c.verify.ft.example.net', cnameRequestedAt: stamp, cnameCheckedAt: stamp,
    lastDnsError: 'api.example.org 尚不可解析：该域名存在，但没有指向平台 CNAME 的可用记录', certificateId: null, needsActionReason: null,
    description: '对外 API', httpsUrl: null, isolationUntil: null, releasedAt: null, createdAt: stamp, updatedAt: stamp, version: 2,
  },
]

const addressSeed: AddressRow[] = [
  {
    id: 'tcp_db', hostname: '1.tcp.ft.example.net', port: 23147, endpoint: '1.tcp.ft.example.net:23147',
    region: 'default', listenDomain: 'ft.example.net', state: 'reserved', usageState: 'online', needsActionReason: null,
    description: '开发数据库', isolationUntil: null, releasedAt: null, createdAt: stamp, updatedAt: stamp, version: 2,
  },
]

/** 端点单独存一份：详情页的停止/启动要真能改变使用状态，否则两页的生命周期演示不闭环。 */
interface PreviewEdge extends EdgeRef {
  resourceKind: 'domains' | 'tcp-addresses'
  resourceId: string
}

const edgeSeed: PreviewEdge[] = [
  { id: 'edge_web', resourceKind: 'domains', resourceId: 'dom_dev', name: 'web', protocol: 'https', state: 'active', desiredState: 'running', deviceId: 'dev_mac', nodeId: 'node_a' },
  { id: 'edge_db', resourceKind: 'tcp-addresses', resourceId: 'tcp_db', name: 'pgsql', protocol: 'tcp', state: 'active', desiredState: 'running', deviceId: 'dev_mac', nodeId: 'node_a' },
]

function read<T>(kind: string, seed: T[]): T[] {
  try {
    const saved = localStorage.getItem(key(kind))
    return saved ? (JSON.parse(saved) as T[]) : seed
  } catch {
    return seed
  }
}

function write<T>(kind: string, rows: T[]): void {
  localStorage.setItem(key(kind), JSON.stringify(rows))
}

const edges = () => read<PreviewEdge>('edges', edgeSeed)
const ref = (edge: PreviewEdge): EdgeRef => ({
  id: edge.id, name: edge.name, protocol: edge.protocol, state: edge.state, desiredState: edge.desiredState, deviceId: edge.deviceId, nodeId: edge.nodeId,
})

const quota = (rows: { state: string }[], limit: number): Quota => {
  const used = rows.filter((row) => !['releasing', 'released'].includes(row.state)).length
  return { used, limit, remaining: Math.max(0, limit - used) }
}

/** 释放先进「释放中」并挂隔离期，隔离期结束后才变「已释放」——预览要演同一条时间线。 */
function beginRelease<T extends { state: string; isolationUntil: string | null }>(row: T): T {
  return { ...row, state: 'releasing', usageState: 'unbound' as UsageState, isolationUntil: new Date(Date.now() + 14 * 86_400_000).toISOString() } as T
}

/** 只抛出、永不返回，因此可以在 `?? missing(...)` 右侧保住调用点的类型。 */
function missing(kind: 'domains' | 'tcp'): never {
  throw new Error(kind === 'domains' ? '域名不存在或已释放。' : 'TCP 地址不存在或已释放。')
}

export const previewApi: GatewayBackend = {
  async listDomains() {
    const items = read<DomainRow>('domains', domainSeed)
    return { items, quota: quota(items, 5) }
  },
  async domainDetail(_tenant, id) {
    const rows = read<DomainRow>('domains', domainSeed)
    const domain = rows.find((row) => row.id === id) ?? missing('domains')
    const certificate = domain.certificateId
      ? {
          id: domain.certificateId, hostname: domain.hostname,
          issuer: domain.kind === 'bringYourOwn' ? "Let's Encrypt" : 'FastTunnel 平台通配证书',
          state: 'deployed' as const, notBefore: stamp,
          notAfter: new Date(Date.now() + 61 * 86_400_000).toISOString(), deployedAt: stamp, renewedAt: null,
          nextRetryAt: null, lastError: null,
          nextRenewAt: new Date(Date.now() + 31 * 86_400_000).toISOString(),
        }
      : null
    const result: DomainDetail = {
      domain, certificate,
      edges: edges().filter((edge) => edge.resourceKind === 'domains' && edge.resourceId === id).map(ref),
      cli: `fasttunnel http 8080 --url https://${domain.hostname}`,
    }
    return result
  },
  async createDomain(_tenant, input) {
    const rows = read<DomainRow>('domains', domainSeed)
    const custom = input.kind === 'custom'
    const hostname = (custom ? input.hostname : `${input.hostname}${platformSuffix}`).toLowerCase()
    if (rows.some((row) => row.hostname === hostname)) throw new Error(`域名 ${hostname} 已被占用。`)
    const at = new Date().toISOString()
    const row: DomainRow = {
      id: crypto.randomUUID(), hostname, kind: custom ? 'bringYourOwn' : 'platformReserved',
      state: custom ? 'pendingVerification' : 'pendingIssuance', usageState: 'unbound', servable: false, userManaged: true,
      cnameTarget: custom ? `${crypto.randomUUID().slice(0, 6)}.verify.ft.example.net` : null,
      cnameRequestedAt: custom ? at : null, cnameCheckedAt: null,
      lastDnsError: custom ? '等待你在 DNS 服务商添加指向平台 CNAME 的记录' : null,
      certificateId: null, needsActionReason: null, description: input.description ?? '', httpsUrl: null,
      isolationUntil: null, releasedAt: null, createdAt: at, updatedAt: at, version: 1,
    }
    write('domains', [row, ...rows])
    return row
  },
  async patchDomain(_tenant, id, description, version) {
    const rows = read<DomainRow>('domains', domainSeed)
    const next = rows.map((row) => {
      if (row.id !== id) return row
      if (version > 0 && row.version !== version) throw new Error('地址记录已被修改，请刷新后重试。')
      return { ...row, description, version: row.version + 1, updatedAt: new Date().toISOString() }
    })
    write('domains', next)
    return next.find((row) => row.id === id)!
  },
  async releaseDomain(_tenant, id) {
    const rows = read<DomainRow>('domains', domainSeed)
    const target = rows.find((row) => row.id === id)
    if (!target) throw new Error('域名不存在或已释放。')
    if (target.usageState === 'online' || target.usageState === 'starting') throw new Error('域名仍有运行中的端点，请先停用端点再释放。')
    const row = beginRelease(target)
    write('domains', rows.map((item) => (item.id === id ? row : item)))
    return row
  },
  async checkDns(_tenant, id) {
    const rows = read<DomainRow>('domains', domainSeed)
    write('domains', rows.map((row) => (row.id === id ? { ...row, cnameCheckedAt: new Date().toISOString(), version: row.version + 1 } : row)))
    return { message: '预览模式不会查询公网 DNS，已记录一次检查时间。' }
  },
  async listAddresses() {
    const items = read<AddressRow>('tcp-addresses', addressSeed)
    return { items, quota: quota(items, 20) }
  },
  async addressDetail(_tenant, id) {
    const rows = read<AddressRow>('tcp-addresses', addressSeed)
    const address = rows.find((row) => row.id === id) ?? missing('tcp')
    const result: AddressDetail = { address, edges: edges().filter((edge) => edge.resourceKind === 'tcp-addresses' && edge.resourceId === id).map(ref), connect: address.endpoint, cli: `fasttunnel tcp 5432 --url tcp://${address.endpoint}` }
    return result
  },
  async createAddress(_tenant, input) {
    const rows = read<AddressRow>('tcp-addresses', addressSeed)
    // 序号和端口都往后接，避免和已预留的行撞车。
    const index = rows.reduce((max, row) => Math.max(max, Number(row.hostname.split('.')[0]) || 0), 0) + 1
    const port = rows.reduce((max, row) => Math.max(max, row.port), portPoolStart) + 1
    const hostname = `${index}.tcp.ft.example.net`
    const endpoint = `${hostname}:${port}`
    const at = new Date().toISOString()
    const row: AddressRow = {
      id: crypto.randomUUID(), hostname, port: Number(port), endpoint, region: input.region || 'default', listenDomain: 'ft.example.net',
      state: 'reserved', usageState: 'unbound', needsActionReason: null, description: input.description ?? '',
      isolationUntil: null, releasedAt: null, createdAt: at, updatedAt: at, version: 1,
    }
    write('tcp-addresses', [row, ...rows])
    return row
  },
  async patchAddress(_tenant, id, description, version) {
    const rows = read<AddressRow>('tcp-addresses', addressSeed)
    const next = rows.map((row) => {
      if (row.id !== id) return row
      if (version > 0 && row.version !== version) throw new Error('地址记录已被修改，请刷新后重试。')
      return { ...row, description, version: row.version + 1, updatedAt: new Date().toISOString() }
    })
    write('tcp-addresses', next)
    return next.find((row) => row.id === id)!
  },
  async releaseAddress(_tenant, id) {
    const rows = read<AddressRow>('tcp-addresses', addressSeed)
    const target = rows.find((row) => row.id === id)
    if (!target) throw new Error('TCP 地址不存在或已释放。')
    if (target.usageState === 'online' || target.usageState === 'starting') throw new Error('地址仍有运行中的端点，请先停用端点再释放。')
    const row = beginRelease(target)
    write('tcp-addresses', rows.map((item) => (item.id === id ? row : item)))
    return row
  },
  async regions() {
    const items = read<AddressRow>('tcp-addresses', addressSeed)
    const total = 1000
    const result: RegionInfo[] = [{ region: 'default', nodes: 1, portsTotal: total, portsFree: total - items.length, available: true }]
    return { items: result }
  },
  async stopEdge(_tenant, edgeId) {
    const all = edges()
    const edge = all.find((item) => item.id === edgeId)
    if (!edge) throw new Error('端点不存在。')
    const next = { ...edge, desiredState: 'stopped', state: 'disabled' }
    saveEdge(next)
    return { id: edge.id, state: next.state, desiredState: next.desiredState, disabledBy: 'user' }
  },
  async startEdge(_tenant, edgeId) {
    const all = edges()
    const edge = all.find((item) => item.id === edgeId)
    if (!edge) throw new Error('端点不存在。')
    const next = { ...edge, desiredState: 'running', state: 'active' }
    saveEdge(next)
    return { id: edge.id, state: next.state, desiredState: next.desiredState, disabledBy: null }
  },
}

/** 端点状态改动要同步回所属资源的使用状态，否则列表与详情会各说一套。 */
function saveEdge(edge: PreviewEdge): void {
  write('edges', edges().map((item) => (item.id === edge.id ? edge : item)))
  const usage: UsageState = edge.state === 'active' ? 'online' : edge.state === 'pending' ? 'starting' : 'offline'
  if (edge.resourceKind === 'domains') {
    const rows = read<DomainRow>('domains', domainSeed)
    write('domains', rows.map((row) => (row.id === edge.resourceId ? { ...row, usageState: usage, version: row.version + 1 } : row)))
  } else {
    const rows = read<AddressRow>('tcp-addresses', addressSeed)
    write('tcp-addresses', rows.map((row) => (row.id === edge.resourceId ? { ...row, usageState: usage, version: row.version + 1 } : row)))
  }
}

/**
 * 客户端台账预览：没有控制面时在浏览器里演一遍「在线 / 离线 / 已撤销」三态，供设计评审。
 * 形状与真实 /v1/devices 逐字一致；撤销在本地即时生效，刷新后回到种子。
 */
const deviceSeed: DeviceRow[] = [
  {
    id: 'dev_mac', name: 'dev-a1b2c3d4e5f6', hostname: 'Studio-Mac', os: 'macOS', arch: 'arm64', clientVersion: '3.10.20',
    virtualIp: '100.64.0.2', state: 'active', online: true, ephemeral: false,
    createdAt: '2026-11-18T02:10:00Z', lastSeenAt: new Date().toISOString(), revokedAt: null, revokedReason: null, expiresAt: null, version: 4,
  },
  {
    id: 'dev_win', name: 'dev-0f1e2d3c4b5a', hostname: 'OFFICE-PC', os: 'Windows', arch: 'x64', clientVersion: '3.10.20',
    virtualIp: '100.64.0.3', state: 'active', online: false, ephemeral: false,
    createdAt: '2026-11-20T06:30:00Z', lastSeenAt: new Date(Date.now() - 30 * 60_000).toISOString(), revokedAt: null, revokedReason: null, expiresAt: null, version: 2,
  },
  {
    id: 'dev_nas', name: 'dev-9a8b7c6d5e4f', hostname: 'nas-box', os: 'Linux', arch: 'x64', clientVersion: '3.9.4',
    virtualIp: null, state: 'revoked', online: false, ephemeral: false,
    createdAt: '2026-11-10T11:00:00Z', lastSeenAt: '2026-11-25T18:00:00Z', revokedAt: '2026-11-26T01:00:00Z',
    revokedReason: '设备丢失，用户在门户撤销', expiresAt: null, version: 6,
  },
]

export const previewDeviceApi = {
  async list(): Promise<{ items: DeviceRow[] }> {
    return { items: read<DeviceRow>('devices', deviceSeed) }
  },
  async revoke(_tenant: string, id: string, reason?: string): Promise<DeviceRow> {
    const rows = read<DeviceRow>('devices', deviceSeed)
    const target = rows.find((row) => row.id === id)
    if (!target) throw new Error('设备不存在。')
    const at = new Date().toISOString()
    const row: DeviceRow = { ...target, state: 'revoked', online: false, revokedAt: at, revokedReason: (reason ?? '').trim() || '用户在门户撤销该客户端', version: target.version + 1 }
    write('devices', rows.map((item) => (item.id === id ? row : item)))
    return row
  },
}
