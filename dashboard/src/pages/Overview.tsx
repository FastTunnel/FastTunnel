import { Link } from 'react-router-dom'
import { formatBytes, formatUptime, healthz } from '../api/client'
import { api } from '../api/api'
import type { Health } from '../api/types'
import { useResource } from '../hooks/useResource'
import { PageTitle } from '../components/Layout'
import { Hint, Mono, Panel, StatusBar, Stats, Table } from '../components/ui'

export function Overview() {
  const health = useResource(() => healthz() as Promise<Health>, 15000)
  const peers = useResource(() => api.peers.list(), 30000)
  const grants = useResource(() => api.peers.grants(), 30000)

  const data = health.data
  const totalGrants = grants.data?.reduce((sum, x) => sum + x.serve.length, 0) ?? 0
  const enrolled = peers.data?.length ?? 0
  const online = peers.data?.filter((x) => x.enabled).length ?? 0
  const openGrants = grants.data?.filter((x) => x.serve.length > 0).length ?? 0

  return (
    <section className="flex min-w-0 flex-col gap-4">
      <PageTitle
        title="概览"
        desc="服务端实时状态。设备与授权在云端维护，客户端接入后自动生效，无需重启。"
      />

      <Stats
        items={[
          { label: '在线客户端', value: data ? String(data.clientsOnline) : '—', hint: '已连接隧道控制端口' },
          { label: '已入网设备', value: String(enrolled), hint: `启用 ${online} · 吊销 ${enrolled - online}`, to: '/admin/peers' },
          { label: 'P2P 授权', value: String(totalGrants), hint: `${openGrants} 台设备对外提供服务`, to: '/admin/grants' },
          { label: '活动连接', value: data ? String(data.activeConnections) : '—', hint: `累计请求 ${data?.requestsTotal ?? 0}` },
          {
            label: '转发流量',
            value: data ? formatBytes(data.bytes.inbound + data.bytes.outbound) : '—',
            hint: `入 ${data ? formatBytes(data.bytes.inbound) : '—'} / 出 ${data ? formatBytes(data.bytes.outbound) : '—'}`,
            to: '/admin/traffic',
          },
        ]}
      />

      <StatusBar loading={health.loading} error={health.error} onRetry={health.refresh} />

      <div className="grid min-w-0 items-start gap-4 xl:grid-cols-2">
        <Panel title="服务运行">
          <Table
            rows={
              data
                ? [
                    ['版本', data.version],
                    ['运行时长', formatUptime(data.uptimeSeconds)],
                    ['Web 站点映射', String(data.webMappings)],
                    ['端口转发映射', String(data.forwardMappings)],
                    ['等待配对的请求', String(data.pendingSwaps)],
                    ['被熔断拒绝', String(data.rejected.banned)],
                    ['白名单拒绝', String(data.rejected.allowlist)],
                    ['凭据（命名 / 旧版）', `${data.credentials.named} / ${data.credentials.legacy}`],
                  ]
                : []
            }
            columns={[
              { key: 'k', header: '项目', width: '45%', render: (row) => row[0] },
              { key: 'v', header: '值', render: (row) => row[1] },
            ]}
            rowKey={(row) => row[0]}
          />
          {data?.credentials.warnings.length ? (
            <Hint>
              <ul className="list-disc space-y-1 pl-4 text-left">
                {data.credentials.warnings.map((warning) => (
                  <li key={warning}>{warning}</li>
                ))}
              </ul>
            </Hint>
          ) : null}
        </Panel>

        <Panel title="下一步">
          <ol className="grid gap-2 text-sm">
            <li>
              在<Link className="text-primary-soft-foreground underline-offset-4 hover:underline" to="/admin/tickets">入网码</Link>页签发一次性码，客户端执行
              <Mono>ftc p2p-enroll wss://节点地址:端口 &lt;码&gt;</Mono> 后即可长期在线。
            </li>
            <li>
              到<Link className="text-primary-soft-foreground underline-offset-4 hover:underline" to="/admin/peers">设备台账</Link>确认设备已上线（<b>最近活跃</b>有更新时间）。
            </li>
            <li>
              在<Link className="text-primary-soft-foreground underline-offset-4 hover:underline" to="/admin/grants">P2P 授权</Link>里给「提供端 ← 访客」放行端口；默认隔离下不授权就连不通。
            </li>
            <li>
              访客本机把代理指向 <Mono>127.0.0.1:Socks5</Mono>，目标写 <Mono>提供端ID.ft:端口</Mono> 即可连通。
            </li>
          </ol>
        </Panel>
      </div>
    </section>
  )
}
