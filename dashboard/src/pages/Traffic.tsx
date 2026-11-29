import { useMemo, useState } from 'react'
import { formatBytes, formatUptime, timeOf } from '../api/client'
import { api } from '../api/api'
import type { ProxyTraffic } from '../api/types'
import { useResource } from '../hooks/useResource'
import { PageTitle } from '../components/Layout'
import { Badge, Empty, Panel, Stats, StatusBar, Table } from '../components/ui'
import { Button } from '../components/ui/button'
import { Input } from '../components/ui/input'

type SortKey = 'bytesTotal' | 'connectionsTotal' | 'activeConnections'

export function Traffic() {
  const traffic = useResource(() => api.traffic(), 10000)
  const [sort, setSort] = useState<SortKey>('bytesTotal')
  const [filter, setFilter] = useState('')

  const data = traffic.data
  const rows = useMemo(() => {
    const list = (data?.proxies ?? []).filter((proxy) => {
      const text = filter.trim().toLowerCase()
      return !text || proxy.proxy.toLowerCase().includes(text) || proxy.client.toLowerCase().includes(text)
    })
    return [...list].sort((a, b) => b[sort] - a[sort])
  }, [data, sort, filter])

  const top = rows[0]

  return (
    <section className="flex min-w-0 flex-col gap-4">
      <PageTitle
        title="流量"
        desc="自服务端启动以来的累计计数，按代理通道统计。速率采集交给 Prometheus（/metrics），这里只给当下快照。"
        action={
          <>
            <Button asChild variant="outline" size="sm">
              <a href="/metrics" target="_blank" rel="noreferrer">
                /metrics
              </a>
            </Button>
            <Button variant="outline" size="sm" onClick={() => traffic.refresh()}>
              刷新
            </Button>
          </>
        }
      />

      <Stats
        items={[
          { label: '总流量', value: data ? formatBytes(data.totalBytesIn + data.totalBytesOut) : '—' },
          { label: '入向', value: data ? formatBytes(data.totalBytesIn) : '—' },
          { label: '出向', value: data ? formatBytes(data.totalBytesOut) : '—' },
          { label: '请求数', value: data ? String(data.requestsTotal) : '—' },
          { label: '活动连接', value: data ? String(data.activeConnections) : '—' },
          { label: '通道数', value: data ? String(data.proxies.length) : '—' },
          {
            label: '被拒绝',
            value: data ? String(data.rejectedBanned + data.rejectedAllowlist) : '—',
            hint: `熔断 ${data?.rejectedBanned ?? 0} · 白名单 ${data?.rejectedAllowlist ?? 0}`,
          },
          { label: '运行时长', value: data ? formatUptime(data.uptimeSeconds) : '—' },
        ]}
      />

      <StatusBar error={traffic.error} refreshedAt={traffic.refreshedAt} loading={traffic.loading} />

      <Panel title={`通道明细（${rows.length}）`}>
        <div className="flex flex-wrap items-center gap-2">
          <Input
            className="min-w-0 flex-1 sm:max-w-xs"
            placeholder="按通道名或客户端过滤"
            value={filter}
            onChange={(event) => setFilter(event.target.value)}
          />
          <div className="flex items-center gap-2">
            {(['bytesTotal', 'connectionsTotal', 'activeConnections'] as SortKey[]).map((key) => (
              <Button key={key} variant={sort === key ? 'default' : 'outline'} size="sm" onClick={() => setSort(key)}>
                {key === 'bytesTotal' ? '按流量' : key === 'connectionsTotal' ? '按连接数' : '按活动连接'}
              </Button>
            ))}
          </div>
        </div>

        {rows.length === 0 ? (
          <Empty>还没有流量记录。有客户端建立过隧道之后这里才会出现数据。</Empty>
        ) : (
          <Table
            rows={rows}
            columns={[
              {
                key: 'proxy',
                header: '通道',
                mono: true,
                render: (x: ProxyTraffic) => (
                  <>
                    <div>{x.proxy}</div>
                    <div className="text-muted-foreground">{x.client}</div>
                  </>
                ),
              },
              { key: 'in', header: '入向', mono: true, render: (x) => formatBytes(x.bytesIn) },
              { key: 'out', header: '出向', mono: true, render: (x) => formatBytes(x.bytesOut) },
              {
                key: 'total',
                header: '合计',
                mono: true,
                render: (x) => (
                  <div className="flex items-center gap-2">
                    <b>{formatBytes(x.bytesTotal)}</b>
                    {top && x.bytesTotal === top.bytesTotal && rows.length > 1 && (
                      <Badge tone="info">
                        {Math.round((x.bytesTotal / ((data?.totalBytesIn ?? 0) + (data?.totalBytesOut ?? 0) || 1)) * 100)}%
                      </Badge>
                    )}
                  </div>
                ),
              },
              { key: 'conn', header: '连接数', mono: true, render: (x) => x.connectionsTotal },
              { key: 'active', header: '活动', mono: true, render: (x) => x.activeConnections },
              {
                key: 'limit',
                header: '限速',
                render: (x) =>
                  x.limitBytesPerSecond > 0 ? (
                    <Badge tone="warn">{formatBytes(x.limitBytesPerSecond)}/s</Badge>
                  ) : x.throttleDelaySeconds > 0 ? (
                    <Badge tone="warn">延迟 {x.throttleDelaySeconds.toFixed(1)}s</Badge>
                  ) : (
                    <span className="text-muted-foreground">不限速</span>
                  ),
              },
              { key: 'first', header: '首次记录', render: (x) => timeOf(x.firstSeenUtc) },
            ]}
            rowKey={(x) => `${x.proxy}|${x.client}`}
          />
        )}
      </Panel>
    </section>
  )
}
