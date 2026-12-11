import { call } from './client'
import type {
  AccessGate,
  AccessState,
  AuditEntry,
  BanRecord,
  EnrollTicket,
  ForwardMapping,
  IssuedTicket,
  OnlineSummary,
  PagedRows,
  Peer,
  PeerAccess,
  PeerGrant,
  Traffic,
  WebMapping,
} from './types'

export type LevelName = 'observe' | 'throttle' | 'block' | 'permanent'
export type SubjectName = 'token' | 'host' | 'account'

/** 与后端 BanRecord.IsActive 对齐：block 及以上且未到期才算生效中。 */
export function isBanActive(record: BanRecord): boolean {
  if (record.level < 2) return false
  if (record.expiresAt === null) return true
  const expires = Date.parse(record.expiresAt)
  return Number.isNaN(expires) ? false : expires > Date.now()
}

export const api = {
  login: (name: string, password: string) => call<string>('Account/GetToken', { name, password }),

  peers: {
    list: () => call<Peer[]>('Peers/List'),
    grants: () => call<PeerGrant[]>('Peers/Grants'),
    tickets: () => call<EnrollTicket[]>('Peers/Tickets'),
    createTicket: (name: string, minutes: number) =>
      call<IssuedTicket>('Peers/Create', { name, minutes }),
    revoke: (id: string, reason?: string) => call('Peers/Revoke', { id, reason }),
    restore: (id: string, reason?: string) => call('Peers/Restore', { id, reason }),
    remove: (id: string, reason?: string) => call('Peers/Remove', { id, reason }),
    allow: (provider: string, visitor: string, ports: string, reason?: string) =>
      call<PeerAccess[]>('Peers/Allow', { provider, visitor, ports, reason }),
    disallow: (provider: string, visitor: string, reason?: string) =>
      call<PeerAccess[]>('Peers/Disallow', { provider, visitor, reason }),
  },

  system: {
    web: () => call<PagedRows<WebMapping>>('System/GetAllWebList'),
    forward: () => call<PagedRows<ForwardMapping>>('System/GetAllForwardList'),
    online: () => call<number>('System/GetOnlineClientCount'),
    summary: () => call<OnlineSummary>('System/GetOnlineSummary'),
  },

  access: {
    state: () => call<AccessState>('Access/State'),
    update: (patch: Partial<AccessGate>) => call<AccessState>('Access/Update', patch),
    // 后端是 [HttpPost] 且无请求体：不给 body 的话 call() 会发 GET，被 SPA 兜底路由接住返回壳页
    clear: () => call<AccessState>('Access/Clear', {}),
  },

  traffic: () => call<Traffic>('Ops/Traffic'),

  abuse: {
    list: () => call<BanRecord[]>('Abuse/List'),
    ban: (input: {
      subjectType: SubjectName
      subject: string
      reason: string
      level: LevelName
      expiresMinutes?: number
    }) => call('Abuse/Ban', input),
    unban: (subjectType: SubjectName, subject: string, reason?: string) =>
      call('Abuse/Unban', { subjectType, subject, reason }),
    audit: (skip: number, take: number, host?: string, action?: string) => {
      const params = new URLSearchParams({ skip: String(skip), take: String(take) })
      if (host) params.set('host', host)
      if (action) params.set('action', action)
      return call<AuditEntry[]>(`Abuse/Audit?${params.toString()}`)
    },
  },
}
