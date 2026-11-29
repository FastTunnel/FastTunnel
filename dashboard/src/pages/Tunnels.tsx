import { RefreshCw } from 'lucide-react'
import { api } from '../api/api'
import { useResource } from '../hooks/useResource'
import { PageTitle } from '../components/Layout'
import { Badge, Empty, Hint, Mono, Panel, StatusBar, Table } from '../components/ui'
import { Button } from '../components/ui/button'

export function Tunnels() {
  const web = useResource(() => api.system.web(), 20000)
  const forward = useResource(() => api.system.forward(), 20000)
  const online = useResource(() => api.system.online(), 15000)

  return (
    <section className="flex min-w-0 flex-col gap-4">
      <PageTitle
        title="隧道映射"
        desc="映射由客户端在自己的 appsettings 里声明、登录时登记，管理台只读展示；要收紧能接什么，去「接入配置」页改闸门。"
        action={
          <>
            <Badge tone="info">在线客户端 {online.data ?? '—'}</Badge>
            <Button
              variant="outline"
              onClick={() => {
                web.refresh()
                forward.refresh()
              }}
            >
              <RefreshCw />
              刷新
            </Button>
          </>
        }
      />

      <StatusBar error={web.error || forward.error} refreshedAt={web.refreshedAt} />

      <Panel title={`Web 站点映射（${web.data?.count ?? 0}）`}>
        {(web.data?.rows ?? []).length === 0 ? (
          <Empty>没有按域名匹配的站点映射。未命中的请求会落到服务端自身的 HTTP 管道。</Empty>
        ) : (
          <Table
            rows={web.data?.rows ?? []}
            columns={[
              { key: 'host', header: '访问域名', mono: true, render: (x) => x.host },
              { key: 'target', header: '内网目标', mono: true, render: (x) => `${x.localIp}:${x.localPort}` },
              { key: 'group', header: '分组', render: (x) => x.group ?? <span className="text-muted-foreground">默认</span> },
              {
                key: 'members',
                header: '组内节点',
                render: (x) => (x.groupMembers > 1 ? <Badge tone="info">{x.groupMembers} 台轮询</Badge> : <span>1</span>),
              },
            ]}
            rowKey={(x) => `${x.host}:${x.localIp}:${x.localPort}`}
          />
        )}
      </Panel>

      <Panel title={`端口转发映射（${forward.data?.count ?? 0}）`}>
        {(forward.data?.rows ?? []).length === 0 ? (
          <Empty>服务端没有已注册的端口转发通道。</Empty>
        ) : (
          <Table
            rows={forward.data?.rows ?? []}
            columns={[
              { key: 'key', header: '通道', mono: true, render: (x) => x.key },
              { key: 'remote', header: '服务端端口', mono: true, render: (x) => <span className="tabular-nums">{x.remotePort}</span> },
              { key: 'local', header: '客户端内网目标', mono: true, render: (x) => `${x.localIp}:${x.localPort}` },
            ]}
            rowKey={(x) => `${x.key}:${x.remotePort}`}
          />
        )}
      </Panel>

      <Hint>
        P2P（<Mono>提供端ID.ft</Mono>）不占用服务端端口，也不出现在以上两张表里：链路在两台设备之间直连或经服务端中继，
        可达性完全由「设备台账 + P2P 授权」决定，请在授权页管理。
      </Hint>
    </section>
  )
}
