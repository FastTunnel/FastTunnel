// 与 FastTunnel.Api 的返回结构一一对应。注意两点后端约定：
// 1. 错误也回 HTTP 200，靠 errorCode 区分（见 Models/ApiResponse.cs）；
// 2. 枚举按数字序列化（未注册 JsonStringEnumConverter），所以 ban 的三个枚举都是数字。

export interface Envelope<T> {
  errorCode: number
  errorMessage: string
  data: T
}

export const ErrorCode = { None: 0, Auth: 1, Exception: 2, NoAccount: 3 } as const

export interface Peer {
  id: string
  name: string
  enabled: boolean
  enrolledAt: string
  lastSeen: string | null
  tokenFingerprint: string
}

export interface PeerAccess {
  peer: string
  ports: string
}

export interface PeerGrant {
  id: string
  enabled: boolean
  serve: PeerAccess[]
  reach: PeerAccess[]
}

export interface EnrollTicket {
  id: string
  name: string
  codeFingerprint: string
  createdAt: string
  expires: string
  usedBy: string | null
}

export interface IssuedTicket {
  id: string
  code: string
  expires: string
}

export interface PagedRows<T> {
  count: number
  rows: T[]
}

export interface WebMapping {
  host: string
  localIp: string
  localPort: number
  group: string | null
  groupMembers: number
}

export interface ForwardMapping {
  /** 服务端 ForwardList 的键（int），不是字符串 */
  key: number
  localIp: string
  localPort: number
  remotePort: number
}

/** 在线客户端打开的一条端口转发。 */
export interface ForwardService {
  remotePort: number
  protocol: string
  localIp: string
  localPort: number
}

/** 一台在线客户端当前打开的服务清单。 */
export interface ClientServices {
  webs: string[]
  forwards: ForwardService[]
  p2pPorts: number[]
  l3Address: string | null
}

export interface ClientSession {
  deviceId: string | null
  remoteIp: string
  protocolVersion: number
  services: ClientServices
}

export interface OnlineUser {
  subject: string
  clients: number
  sessions: ClientSession[]
}

/** System/GetOnlineSummary：在线用户 + 在线客户端 + 每客户端服务明细。 */
export interface OnlineSummary {
  usersOnline: number
  clientsOnline: number
  users: OnlineUser[]
}

/** 与 FastTunnel.Core/Configuration/AccessGatePatch 对应；null = 这一项不改。 */
export interface AccessGate {
  enableForward: boolean | null
  webDomain: string | null
  allowPorts: AllowPortRule[] | null
  maxPortsPerClient: number | null
  webDomainBlacklist: string[] | null
  webAllowAccessIps: string[] | null
  trustedProxyIps: string[] | null
}

export interface AllowPortRule {
  single: number
  start: number
  end: number
}

export interface AccessState {
  binPort: number
  effective: AccessGate
  overridden: string[]
  hasOverride: boolean
  overrideFile: string
  warnings: string[]
  reloaded: boolean
}

export interface Health {
  status: string
  uptimeSeconds: number
  version: string
  clientsOnline: number
  webMappings: number
  forwardMappings: number
  activeConnections: number
  pendingSwaps: number
  proxyCount: number
  requestsTotal: number
  rejected: { banned: number; allowlist: number }
  bytes: { inbound: number; outbound: number }
  credentials: { named: number; legacy: number; warnings: string[] }
}

export interface ProxyTraffic {
  proxy: string
  client: string
  bytesIn: number
  bytesOut: number
  bytesTotal: number
  connectionsTotal: number
  activeConnections: number
  throttleDelaySeconds: number
  limitBytesPerSecond: number
  firstSeenUtc: string
}

export interface Traffic {
  uptimeSeconds: number
  totalBytesIn: number
  totalBytesOut: number
  requestsTotal: number
  rejectedBanned: number
  rejectedAllowlist: number
  activeConnections: number
  throttleDelaySeconds: number
  proxies: ProxyTraffic[]
}

export type BanSubjectType = 0 | 1 | 2
export type BanLevel = 0 | 1 | 2 | 3

export interface BanRecord {
  id: string
  groupId: string
  subjectType: BanSubjectType
  subject: string
  level: BanLevel
  ruleId: string | null
  score: number
  evidenceId: string | null
  reason: string | null
  operator: string | null
  createdAt: string
  expiresAt: string | null
}

export interface AuditEntry {
  timestamp: string
  action: string
  clientIp: string | null
  host: string | null
  path: string | null
  method: string | null
  tokenFingerprint: string | null
  banId: string | null
  groupId: string | null
  ruleId: string | null
  score: number
  evidenceId: string | null
  level: string | null
  operator: string | null
  detail: string | null
}
