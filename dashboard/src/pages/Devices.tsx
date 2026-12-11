import { useCallback, useEffect, useRef, useState } from 'react'
import { LogOut, MonitorSmartphone, RefreshCw } from 'lucide-react'
import { ControlError, deviceApi, gatewayPreview } from '@/api/gateway'
import type { DeviceRow } from '@/api/gateway'
import { previewDeviceApi } from './GatewayPreview'
import { useAccount } from '@/components/ControlAccount'
import { PageTitle } from '@/components/AppShell'
import { Badge, Hint, Mono, Table, describeError, prompt, useAction, useBrowserTitle } from '@/components/ui'
import type { Column } from '@/components/ui'
import { Button } from '@/components/ui/button'
import { Skeleton } from '@/components/ui/skeleton'
import { Alert, AlertDescription } from '@/components/ui/alert'

/**
 * C 端「客户端管理」：列出用本账号登录过的 FastTunnel 客户端（桌面 / CLI），含历史与在线状态。
 *
 * 数据来自控制面 /v1/devices（无控制面时走浏览器预览）。在线状态由客户端心跳决定，页面每 10 秒静默刷新一次，
 * 已撤销与过期行作为历史保留并标注状态。撤销会吊销该设备专属的入网凭据，客户端需重新登录才能继续使用。
 */

const api = gatewayPreview ? previewDeviceApi : deviceApi

function when(value: string | null): string {
  return value ? new Date(value).toLocaleString('zh-CN', { hour12: false }) : '—'
}

/** 操作系统 + 架构 + 版本合成一行可读的客户端标识；字段缺失时逐项退让，不显示空占位。 */
function deviceLabel(row: DeviceRow): string {
  const os = row.os ?? '未知系统'
  const arch = row.arch ? ` ${row.arch}` : ''
  const version = row.clientVersion ? ` · v${row.clientVersion.replace(/^v/i, '')}` : ''
  return `${os}${arch}${version}`
}

/** 优先展示客户端自报主机名，退回台账名；都没有时给设备号短形式。 */
function displayName(row: DeviceRow): string {
  return row.hostname || row.name || row.id
}

function StatusCell({ row }: { row: DeviceRow }) {
  if (row.state === 'revoked') return <Badge tone="err">已撤销</Badge>
  if (row.state === 'expired') return <Badge tone="neutral">已过期</Badge>
  return row.online ? <Badge tone="ok">在线</Badge> : <Badge tone="neutral">离线</Badge>
}

/** 每 10 秒一次，与页面轮询同量级；太短会给控制面与心跳徒增压力。 */
const REFRESH_MS = 10_000

export default function Devices() {
  useBrowserTitle('客户端管理 · FastTunnel')
  const { tenant } = useAccount()
  const tenantId = tenant?.id ?? null

  const [rows, setRows] = useState<DeviceRow[]>([])
  const [loading, setLoading] = useState(true)
  const [fatal, setFatal] = useState('')
  const [tick, setTick] = useState(0)
  const loaded = useRef(false)
  const { busy, run } = useAction(() => setTick((value) => value + 1))

  const reload = useCallback(() => setTick((value) => value + 1), [])

  useEffect(() => {
    if (!tenantId && !gatewayPreview) {
      setRows([])
      setLoading(false)
      return
    }
    const abort = new AbortController()
    let alive = true
    if (!loaded.current) setLoading(true)
    setFatal('')
    void (async () => {
      try {
        const { items } = await api.list(tenantId ?? '', abort.signal)
        if (!alive) return
        setRows(items)
        loaded.current = true
      } catch (reason) {
        if (abort.signal.aborted || !alive) return
        if (reason instanceof ControlError && reason.unauthorized) return
        setFatal(describeError(reason) || '无法加载客户端列表')
      } finally {
        if (alive) setLoading(false)
      }
    })()
    return () => { alive = false; abort.abort() }
  }, [tick, tenantId])

  // 在线状态是随时间变化的：静默轮询，让「离线」在客户端上线后自动翻成「在线」，无需手动刷新。
  useEffect(() => {
    if (!tenantId && !gatewayPreview) return
    const timer = setInterval(() => setTick((value) => value + 1), REFRESH_MS)
    return () => clearInterval(timer)
  }, [tenantId])

  async function revoke(row: DeviceRow) {
    const result = await prompt({
      title: '撤销这台客户端？',
      body: `${displayName(row)}（${deviceLabel(row)}）的入网凭据将被吊销，这台设备需要重新登录才能继续使用。`,
      label: '撤销原因（可选）',
      placeholder: '例如：设备丢失',
      optional: true,
      confirmText: '撤销',
      danger: true,
    })
    if (!result.ok) return
    await run('撤销客户端', async () => {
      const updated = await api.revoke(tenantId ?? '', row.id, result.value)
      setRows((items) => items.map((item) => (item.id === row.id ? updated : item)))
    })
  }

  const columns: Column<DeviceRow>[] = [
    {
      key: 'device',
      header: '客户端',
      render: (row) => (
        <span className="flex min-w-0 items-center gap-2">
          <MonitorSmartphone className="size-4 shrink-0 text-muted-foreground" />
          <span className="grid min-w-0">
            <span className="truncate font-medium">{displayName(row)}</span>
            <span className="text-xs text-muted-foreground">{deviceLabel(row)}</span>
          </span>
        </span>
      ),
    },
    { key: 'status', header: '状态', width: '96px', render: (row) => <StatusCell row={row} /> },
    { key: 'lastSeen', header: '最近在线', width: '180px', render: (row) => <span className="text-sm">{when(row.lastSeenAt)}</span> },
    { key: 'since', header: '首次登录', width: '180px', render: (row) => <span className="text-sm text-muted-foreground">{when(row.createdAt)}</span> },
    {
      key: 'ip',
      header: '虚拟 IP',
      render: (row) => (row.virtualIp ? <Mono>{row.virtualIp}</Mono> : <span className="text-sm text-muted-foreground">—</span>),
    },
    {
      key: 'action',
      header: '',
      width: '96px',
      render: (row) => row.state === 'revoked'
        ? <Hint className="text-xs">{row.revokedReason ? `已撤销：${row.revokedReason}` : '已撤销'}</Hint>
        : <Button variant="ghost" size="sm" disabled={busy || (!tenantId && !gatewayPreview)} onClick={() => void revoke(row)}><LogOut />撤销</Button>,
    },
  ]

  return (
    <div className="grid w-full gap-6">
      <PageTitle
        title="客户端管理"
        desc="查看用本账号登录过的 FastTunnel 客户端（桌面与命令行），含历史记录与在线状态。"
        action={
          <Button variant="outline" size="sm" disabled={loading} onClick={reload}>
            <RefreshCw />刷新
          </Button>
        }
      />
      {fatal ? (
        <Alert variant="destructive">
          <AlertDescription>
            <p>{fatal}</p>
            <Button variant="outline" size="sm" onClick={reload}>重试</Button>
          </AlertDescription>
        </Alert>
      ) : loading && !rows.length ? (
        <div className="grid gap-3">{Array.from({ length: 3 }).map((_, index) => <Skeleton key={index} className="h-16 w-full" />)}</div>
      ) : (
        <Table rows={rows} columns={columns} rowKey={(row) => row.id} />
      )}
      <Hint>在线状态由客户端每 {REFRESH_MS / 1000} 秒左右的心跳决定；这台设备退出或长时间离线后会显示为「离线」。撤销后需在该设备重新登录。</Hint>
    </div>
  )
}
