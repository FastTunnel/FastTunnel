/**
 * 云控制面（FastTunnel.Control）的 `/v1` 客户端。
 *
 * 与控制台的自托管接口（`/api` + JWT）是两套身份平面：控制面用浏览器会话 Cookie + CSRF 双提交，
 * 所以这里独立走 `credentials: same-origin`，不复用 client.ts 的 Bearer 信封。
 * 开发态由 vite 把 /v1 代理到控制面（FT_GATEWAY_API_TARGET），生产态要求同源部署。
 */

export type GatewayKind = 'domains' | 'tcp-addresses'

/** 预览模式：没有控制面时只在浏览器里演一遍，供设计评审用。 */
export const gatewayPreview = import.meta.env.DEV && import.meta.env.VITE_FT_GATEWAY_PREVIEW === '1'

export type DomainKind = 'development' | 'platformReserved' | 'bringYourOwn'
export type ResourceState = 'pendingVerification' | 'pendingIssuance' | 'available' | 'needsAction' | 'releasing' | 'released'
export type AddressState = 'reserved' | 'needsAction' | 'releasing' | 'released'
export type UsageState = 'unbound' | 'starting' | 'online' | 'offline'
export type CertificateState = 'pending' | 'issued' | 'deployed' | 'failed' | 'expired'
export type OperationState = 'pending' | 'running' | 'succeeded' | 'failed' | 'superseded'

export interface DomainRow {
  id: string
  hostname: string
  kind: DomainKind
  state: ResourceState
  usageState: UsageState
  servable: boolean
  userManaged: boolean
  cnameTarget: string | null
  cnameRequestedAt: string | null
  cnameCheckedAt: string | null
  lastDnsError: string | null
  certificateId: string | null
  needsActionReason: string | null
  description: string
  httpsUrl: string | null
  isolationUntil: string | null
  releasedAt: string | null
  createdAt: string
  updatedAt: string
  version: number
}

export interface AddressRow {
  id: string
  hostname: string
  port: number
  endpoint: string
  region: string
  listenDomain: string
  state: AddressState
  usageState: UsageState
  needsActionReason: string | null
  description: string
  isolationUntil: string | null
  releasedAt: string | null
  createdAt: string
  updatedAt: string
  version: number
}

export interface CertificateInfo {
  id: string
  hostname: string
  issuer: string
  state: CertificateState
  notBefore: string
  notAfter: string
  deployedAt: string | null
  renewedAt: string | null
  nextRetryAt: string | null
  nextRenewAt: string | null
  lastError: string | null
}

export interface EdgeRef {
  id: string
  name: string
  protocol: string
  state: string
  desiredState: string
  deviceId: string
  nodeId: string | null
}

export interface Quota {
  used: number
  limit: number
  remaining: number
}

/** 一台入网客户端设备。控制面 /v1/devices 的返回，台账只展示自报信息与在线，不含任何凭据。 */
export interface DeviceRow {
  id: string
  name: string
  hostname: string | null
  os: string | null
  arch: string | null
  clientVersion: string | null
  virtualIp: string | null
  state: 'active' | 'ephemeral' | 'revoked' | 'expired'
  online: boolean
  ephemeral: boolean
  createdAt: string
  lastSeenAt: string | null
  revokedAt: string | null
  revokedReason: string | null
  expiresAt: string | null
  version: number
}

export interface RegionInfo {
  region: string
  nodes: number
  portsTotal: number
  portsFree: number
  available: boolean
}

export interface DomainDetail {
  domain: DomainRow
  certificate: CertificateInfo | null
  edges: EdgeRef[]
  cli: string
}

export interface AddressDetail {
  address: AddressRow
  edges: EdgeRef[]
  connect: string
  cli: string
}

export interface OperationRow {
  id: string
  kind: string
  targetType: string | null
  targetId: string | null
  state: OperationState
  attempts: number
  maxAttempts: number
  nextAttemptAt: string | null
  lastError: string | null
  updatedAt: string
}

export interface Workspace {
  id: string
  slug: string
  name: string
  role: 'owner' | 'admin' | 'member'
  status: string
  p2pEnabled: boolean
  tcpEnabled: boolean
}

export interface Me {
  accountId: string
  actorType: string
  workspaces: Workspace[]
}

/** 账号画像：安全页显示的真实状态，控制面 /v1/auth/profile 的返回，不含任何凭据。 */
export interface Profile {
  email: string
  displayName: string | null
  status: 'active' | 'pendingVerification' | 'locked' | 'suspended' | 'deleted'
  emailConfirmed: boolean
  activationExpiresAt: string | null
  deletionRequestedAt: string | null
}

/** 一条登录会话：页面用它显示设备、来源与最近活动，并只对仍可用的会话提供「下线」。 */
export interface SessionRow {
  id: string
  createdAt: string
  lastUsedAt: string
  expiresAt: string
  active: boolean
  revokedAt: string | null
  revokedReason: string | null
  ip: string | null
  userAgent: string | null
  current: boolean
}

/** 控制面的错误带机器码，页面要按码给下一步，而不是只把文案打出来。 */
export class ControlError extends Error {
  readonly code: string
  readonly status: number
  readonly target: string | null

  constructor(message: string, code: string, status: number, target: string | null) {
    super(message)
    this.code = code
    this.status = status
    this.target = target
  }

  get unauthorized(): boolean {
    return this.status === 401 || this.code === 'unauthenticated'
  }

  /** 把错误码翻译成用户下一步能做的事。 */
  get hint(): string {
    switch (this.code) {
      case 'domain_taken': return '换一个名称，或释放本工作空间里不再使用的域名。'
      case 'domain_isolation': return '隔离期是为了防止旧仿冒接管流量，到期后可重新申请。'
      case 'domain_releasing': return '该域名正在释放，等后台收敛作业完成后再试。'
      case 'domain_in_use': return '先到端点页停止使用该域名的端点，再释放域名。'
      case 'domain_reserved': return '该名称由平台保留，请改用其它子域名。'
      case 'version_conflict': return '记录已被改动，重新加载后再提交。'
      case 'idempotency_key_reuse': return '该幂等键已用于另一次提交，请刷新列表确认结果。'
      case 'no_capacity': return '暂无可承接的节点，稍后重试或联系运营扩容节点。'
      case 'csrf_failed': return '会话凭据已刷新，请重新提交一次。'
      default: return ''
    }
  }
}

/** 未登录时由页面接管：控制面会话与自托管令牌不是同一套，不能沿用 client.ts 的跳转。 */
let onUnauthorized: () => void = () => {}

export function setControlUnauthorizedHandler(handler: () => void): void {
  onUnauthorized = handler
}

let csrfToken = ''
let csrfPending: Promise<string> | null = null

function problem(payload: unknown, status: number): ControlError {
  const body = (payload ?? {}) as { code?: string; detail?: string; title?: string; target?: string }
  return new ControlError(body.detail || body.title || `请求失败（HTTP ${status}）`, body.code ?? 'unknown', status, body.target ?? null)
}

interface RequestOptions {
  method?: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE'
  body?: Record<string, unknown>
  query?: Record<string, string | number | undefined>
  idempotencyKey?: string
  signal?: AbortSignal
  /** 登录/注册一类端点在建立会话前调用：CSRF 令牌要由已认证主体现签，此时不能去取。 */
  anonymous?: boolean
}

async function send<T>(path: string, options: RequestOptions = {}, retryCsrf = true, allowRefresh = true): Promise<T> {
  const method = options.method ?? 'GET'
  const params = new URLSearchParams()
  for (const [key, value] of Object.entries(options.query ?? {})) {
    if (value !== undefined && value !== '') params.set(key, String(value))
  }
  const headers: Record<string, string> = { Accept: 'application/json' }
  if (options.body !== undefined) headers['Content-Type'] = 'application/json'
  if (options.idempotencyKey) headers['Idempotency-Key'] = options.idempotencyKey
  if (method !== 'GET' && !options.anonymous) {
    if (!csrfToken) await refreshCsrf()
    headers['X-CSRF-Token'] = csrfToken
  }

  const suffix = params.size ? `?${params.toString()}` : ''
  const response = await fetch(`/v1/${path}${suffix}`, {
    method,
    credentials: 'same-origin',
    headers,
    signal: options.signal,
    body: options.body === undefined ? undefined : JSON.stringify(options.body),
  })

  if (response.status === 401) {
    // 访问令牌只有几分钟寿命，过期不等于掉线：先用刷新令牌静默续期并重放原请求，
    // 刷新也失败（登出、改密、会话被撤销）才切回登录卡。匿名请求（登录前）不做刷新。
    if (allowRefresh && !options.anonymous && await tryRefresh()) {
      return send<T>(path, options, retryCsrf, false)
    }
    onUnauthorized()
    throw problem(await response.json().catch(() => null), 401)
  }
  if (response.status === 204) return undefined as T
  const payload = await response.json().catch(() => null)
  if (!response.ok) {
    const error = problem(payload, response.status)
    // CSRF 令牌绑定到请求主体，工作空间切换或会话轮换后会失效：重取一次再重试，而不是让用户刷新页面。
    if (retryCsrf && error.code === 'csrf_failed') {
      csrfToken = ''
      return send<T>(path, options, false)
    }
    throw error
  }
  return payload as T
}

/**
 * 单飞的静默刷新：同一时刻多个请求撞上 401 只发起一次刷新调用。
 * 刷新接口走匿名通道（跳过 CSRF 预取）——访问令牌过期时请求主体是匿名的，
 * 服务端 CSRF 闸门本来就放行；走正常通道反而会在过期状态下递归取 CSRF 造成死等。
 */
let refreshInflight: Promise<boolean> | null = null

function tryRefresh(): Promise<boolean> {
  refreshInflight ??= send<{ accountId: string }>('auth/refresh', { method: 'POST', anonymous: true }, false, false)
    .then(() => true)
    .catch(() => false)
    .finally(() => { refreshInflight = null })
  return refreshInflight
}

async function refreshCsrf(): Promise<string> {
  csrfPending ??= send<{ csrfToken: string }>('auth/csrf').then((value) => value.csrfToken).finally(() => { csrfPending = null })
  csrfToken = await csrfPending
  return csrfToken
}

/** 会话失效后重新拿到可用令牌。 */
export function resetCsrf(): void {
  csrfToken = ''
}

/** 控制面 verify-email 成功后会顺带建立会话（响应带 session），并自动创建工作空间。 */
export interface VerifyEmailResult {
  message?: string
  tenantId: string
  tenantSlug: string
  firstTime: boolean
  session: { accountId: string; sessionId: string; expiresAt: string } | null
}

/** 退出请求落定前，别让刚挂载的首页用 /auth/me 读到退出前的旧会话。 */
let logoutPending: Promise<void> | null = null

export const controlAuth = {
  me: async (signal?: AbortSignal) => {
    if (logoutPending) await logoutPending
    return send<Me>('auth/me', { signal })
  },
  login: (email: string, password: string) =>
    send<{ accountId: string; sessionId: string; expiresAt: string }>('auth/login', { method: 'POST', anonymous: true, body: { email, password } })
      .then(async (value) => { resetCsrf(); await refreshCsrf(); return value }),
  register: (email: string, password: string, displayName?: string) =>
    send<{ message?: string; requiresVerification?: boolean }>('auth/register', { method: 'POST', anonymous: true, body: { email, password, displayName } }),
  verifyEmail: (token: string) => send<VerifyEmailResult>('auth/verify-email', { method: 'POST', anonymous: true, body: { token } }),
  resendVerification: (email: string) =>
    send<{ message?: string }>('auth/resend-verification', { method: 'POST', anonymous: true, body: { email } }),
  logout: () => {
    const pending = send<void>('auth/logout', { method: 'POST' }).finally(resetCsrf)
    logoutPending = pending.then(() => undefined, () => undefined).finally(() => { logoutPending = null })
    return pending
  },
  profile: (signal?: AbortSignal) => send<Profile>('auth/profile', { signal }),
  changePassword: (currentPassword: string, password: string) =>
    send<void>('auth/password/change', { method: 'POST', body: { currentPassword, password } }),
  sessions: (skip: number, take: number, signal?: AbortSignal) =>
    send<{ items: SessionRow[]; total: number }>('auth/sessions', { query: { skip, take }, signal }),
  revokeSession: (sessionId: string) => send<void>(`auth/sessions/${encodeURIComponent(sessionId)}`, { method: 'DELETE' }),
  requestDeletion: () => send<{ message?: string }>('auth/account/delete', { method: 'POST' }),
}

export interface CreateDomainInput {
  hostname: string
  kind?: 'platform' | 'custom'
  description?: string
}

export const tunnelAccess = {
  status: (tenantId: string, signal?: AbortSignal) => send<{ available: boolean; active: boolean; port: number | null }>(`tenants/${encodeURIComponent(tenantId)}/tunnel-access`, { signal }),
  issue: (tenantId: string, replace: boolean) => send<{ token: string; agentUrl: string }>(`tenants/${encodeURIComponent(tenantId)}/tunnel-access`, { method: 'POST', query: { replace: String(replace) } }),
  revoke: (tenantId: string) => send<void>(`tenants/${encodeURIComponent(tenantId)}/tunnel-access`, { method: 'DELETE' }),
  /** 服务端记住客户端要转发的本机端口：桌面客户端打开就按它自动发布，不再要人在电脑上填。 */
  savePort: (tenantId: string, port: number) =>
    send<{ port: number }>(`tenants/${encodeURIComponent(tenantId)}/tunnel-access/config`, { method: 'PUT', body: { port } }),
  /** 桌面客户端登录：页面里确认一次性配对码，令牌由客户端自己兑换，网页不接触令牌。 */
  approvePairing: (tenantId: string, pairing: string) =>
    send<{ approved: boolean }>(`tenants/${encodeURIComponent(tenantId)}/pairing/approve`, { method: 'POST', body: { pairing } }),
}

export const deviceApi = {
  list: (tenantId: string, signal?: AbortSignal) => send<{ items: DeviceRow[] }>('devices', { query: { tenantId }, signal }),
  revoke: (tenantId: string, id: string, reason?: string) =>
    send<DeviceRow>(`devices/${encodeURIComponent(id)}/revoke`, { method: 'POST', query: { tenantId }, body: { reason } }),
}

export function webTunnelCommand(localPort: string, hostname: string, custom = false): string {
  return `${clientExecutable()} http ${localPort} --domain ${custom ? hostname : hostname.split('.')[0]}`
}
export function clientExecutable(): string {
  return /Windows/i.test(navigator.userAgent) ? './FastTunnel.Client.exe' : './FastTunnel.Client'
}

/** 停/启端点只需回显状态，页面按此收敛「在线/已停用」。 */
export interface EdgeStateResult {
  id: string
  state: string
  desiredState: string
  disabledBy: string | null
}

/**
 * 两页依赖的能力集合。真实控制面与浏览器预览各自实现一份，
 * 页面只写一条数据路径，避免预览代码和真实代码在半年后分叉成两个页面。
 */
export interface GatewayBackend {
  listDomains: (tenantId: string, signal?: AbortSignal) => Promise<{ items: DomainRow[]; quota: Quota }>
  domainDetail: (tenantId: string, id: string, signal?: AbortSignal) => Promise<DomainDetail>
  createDomain: (tenantId: string, input: CreateDomainInput, idempotencyKey: string) => Promise<DomainRow>
  patchDomain: (tenantId: string, id: string, description: string, version: number) => Promise<DomainRow>
  releaseDomain: (tenantId: string, id: string) => Promise<DomainRow>
  checkDns: (tenantId: string, id: string) => Promise<{ message: string }>
  listAddresses: (tenantId: string, signal?: AbortSignal) => Promise<{ items: AddressRow[]; quota: Quota }>
  addressDetail: (tenantId: string, id: string, signal?: AbortSignal) => Promise<AddressDetail>
  createAddress: (tenantId: string, input: { region?: string; description?: string }, idempotencyKey: string) => Promise<AddressRow>
  patchAddress: (tenantId: string, id: string, description: string, version: number) => Promise<AddressRow>
  releaseAddress: (tenantId: string, id: string) => Promise<AddressRow>
  regions: (tenantId: string, signal?: AbortSignal) => Promise<{ items: RegionInfo[] }>
  /** 规格要求详情页提供端点停止入口：地址保留，转发停掉。 */
  stopEdge: (tenantId: string, edgeId: string) => Promise<EdgeStateResult>
  startEdge: (tenantId: string, edgeId: string) => Promise<EdgeStateResult>
}

/** 域名与 TCP 地址两页共用的读接口：列表带配额，详情带证书与关联端点。 */
export const gatewayApi: GatewayBackend = {
  listDomains: (tenantId, signal) =>
    send<{ items: DomainRow[]; quota: Quota }>('domains', { query: { tenantId }, signal }),

  domainDetail: (tenantId, id, signal) =>
    send<DomainDetail>(`domains/${encodeURIComponent(id)}`, { query: { tenantId }, signal }),

  createDomain: (tenantId, input, key) =>
    send<DomainRow>('domains', { method: 'POST', body: { ...input, tenantId }, idempotencyKey: key }),

  patchDomain: (tenantId, id, description, version) =>
    send<DomainRow>(`domains/${encodeURIComponent(id)}`, { method: 'PATCH', body: { description, version }, query: { tenantId } }),

  releaseDomain: (tenantId, id) =>
    send<DomainRow>(`domains/${encodeURIComponent(id)}`, { method: 'DELETE', query: { tenantId } }),

  checkDns: (tenantId, id) =>
    send<{ operationId: string; message: string }>(`domains/${encodeURIComponent(id)}/check-dns`, { method: 'POST', query: { tenantId } }),

  listAddresses: (tenantId, signal) =>
    send<{ items: AddressRow[]; quota: Quota }>('tcp-addresses', { query: { tenantId }, signal }),

  addressDetail: (tenantId, id, signal) =>
    send<AddressDetail>(`tcp-addresses/${encodeURIComponent(id)}`, { query: { tenantId }, signal }),

  createAddress: (tenantId, input, key) =>
    send<AddressRow>('tcp-addresses', { method: 'POST', body: { ...input, tenantId }, idempotencyKey: key }),

  patchAddress: (tenantId, id, description, version) =>
    send<AddressRow>(`tcp-addresses/${encodeURIComponent(id)}`, { method: 'PATCH', body: { description, version }, query: { tenantId } }),

  releaseAddress: (tenantId, id) =>
    send<AddressRow>(`tcp-addresses/${encodeURIComponent(id)}`, { method: 'DELETE', query: { tenantId } }),

  regions: (tenantId, signal) =>
    send<{ items: RegionInfo[] }>('tcp-addresses/regions', { query: { tenantId }, signal }),

  stopEdge: (tenantId, edgeId) =>
    send<EdgeStateResult>(`edges/${encodeURIComponent(edgeId)}/stop`, { method: 'POST', query: { tenantId } }),

  startEdge: (tenantId, edgeId) =>
    send<EdgeStateResult>(`edges/${encodeURIComponent(edgeId)}/start`, { method: 'POST', query: { tenantId } }),
}

/** 后台作业进度：域名详情的 DNS/TLS 段落用它说明「正在做什么、下次什么时候重试」。 */
export function listOperations(tenantId: string, state?: string, signal?: AbortSignal): Promise<{ items: OperationRow[] }> {
  return send<{ items: OperationRow[] }>('operations', { query: { tenantId, state }, signal })
}

/** 一次会话内稳定的幂等键前缀：页面刷新后重试同一动作才算同一个事件。 */
export function idempotencyKey(scope: string): string {
  return `${scope}-${crypto.randomUUID()}`
}
