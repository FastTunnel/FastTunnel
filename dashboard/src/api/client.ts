import { ErrorCode, type Envelope } from './types'

const TOKEN_KEY = 'fasttunnel.ui.token'

// 构建时预渲染官网首页会在 Node 里加载这个模块，没有 localStorage。
let token = typeof localStorage === 'undefined' ? '' : (localStorage.getItem(TOKEN_KEY) ?? '')

export function authToken(): string {
  return token
}

export function setAuthToken(value: string): void {
  token = value
  if (value) localStorage.setItem(TOKEN_KEY, value)
  else localStorage.removeItem(TOKEN_KEY)
}

/** 未登录 / token 过期时由 App 注册的处理函数统一收口，避免每个页面各自跳登录。 */
let onUnauthenticated: () => void = () => {}

export function setUnauthenticatedHandler(handler: () => void): void {
  onUnauthenticated = handler
}

export class ApiError extends Error {
  readonly code: number

  constructor(message: string, code: number) {
    super(message)
    this.code = code
  }
}

function headers(json: boolean): Record<string, string> {
  const result: Record<string, string> = {}
  if (token) result.Authorization = `Bearer ${token}`
  if (json) result['Content-Type'] = 'application/json'
  return result
}

/**
 * 走 ApiResponse 信封的管理接口。后端的失败也是 HTTP 200，所以一律看 errorCode；
 * errorCode=1 表示 JWT 缺失或过期，直接交回登录页。
 */
export async function call<T>(path: string, body?: unknown): Promise<T> {
  const response = await fetch(`/api/${path}`, {
    method: body === undefined ? 'GET' : 'POST',
    headers: headers(body !== undefined),
    body: body === undefined ? undefined : JSON.stringify(body),
  })

  if (response.status === 401 || response.status === 403) {
    setAuthToken('')
    onUnauthenticated()
    throw new ApiError('登录已过期，请重新登录', ErrorCode.Auth)
  }

  const envelope = (await response.json()) as Envelope<T>
  if (envelope.errorCode !== ErrorCode.None) {
    if (envelope.errorCode === ErrorCode.Auth) {
      setAuthToken('')
      onUnauthenticated()
    }
    throw new ApiError(envelope.errorMessage || '请求失败', envelope.errorCode)
  }

  return envelope.data
}

/** /healthz 与 /metrics 不走信封：前者是裸 JSON，后者是 Prometheus 文本。 */
export async function healthz(): Promise<unknown> {
  const response = await fetch('/healthz', { headers: headers(false) })
  const payload = (await response.json()) as { status?: string; error?: string }
  if (payload.error) throw new ApiError(payload.error, ErrorCode.Auth)
  return payload
}

export function formatBytes(value: number): string {
  if (!Number.isFinite(value) || value < 1024) return `${value} B`
  const units = ['KB', 'MB', 'GB', 'TB', 'PB']
  let size = value
  let index = -1
  do {
    size /= 1024
    index++
  } while (size >= 1024 && index < units.length - 1)
  return `${size.toFixed(size < 10 ? 2 : 1)} ${units[index]}`
}

export function formatUptime(seconds: number): string {
  const left = Math.max(0, Math.floor(seconds))
  const days = Math.floor(left / 86400)
  const hours = Math.floor((left % 86400) / 3600)
  const minutes = Math.floor((left % 3600) / 60)
  if (days) return `${days} 天 ${hours} 小时`
  if (hours) return `${hours} 小时 ${minutes} 分`
  return `${minutes} 分 ${left % 60} 秒`
}

export function timeOf(value: string | null): string {
  if (!value) return '—'
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? value : date.toLocaleString('zh-CN')
}

export function agoOf(value: string | null): string {
  if (!value) return '从未连接'
  const diff = Date.now() - new Date(value).getTime()
  if (Number.isNaN(diff)) return '—'
  if (diff < 60_000) return `${Math.max(1, Math.round(diff / 1000))} 秒前`
  if (diff < 3_600_000) return `${Math.round(diff / 60_000)} 分钟前`
  if (diff < 86_400_000) return `${Math.round(diff / 3_600_000)} 小时前`
  return `${Math.round(diff / 86_400_000)} 天前`
}

/** 未来时刻的剩余时长，用于「还有多久过期」。 */
export function untilOf(value: string | null): string {
  const diff = new Date(value ?? '').getTime() - Date.now()
  if (Number.isNaN(diff)) return '—'
  if (diff <= 0) return '已过期'
  if (diff < 3_600_000) return `${Math.max(1, Math.round(diff / 60_000))} 分钟`
  if (diff < 86_400_000) return `${Math.round(diff / 3_600_000)} 小时`
  return `${Math.round(diff / 86_400_000)} 天`
}
