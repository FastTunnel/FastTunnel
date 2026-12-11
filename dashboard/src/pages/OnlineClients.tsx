import { RefreshCw } from 'lucide-react'
import { api } from '../api/api'
import type { ClientSession } from '../api/types'
import { useResource } from '../hooks/useResource'
import { PageTitle } from '../components/Layout'
import { Badge, Empty, Hint, Mono, Panel, StatusBar, Table } from '../components/ui'
import { Button } from '../components/ui/button'

const dash = (value: string) => (value ? value : <span className="text-muted-foreground">—</span>)

function websOf(session: ClientSession) {
  const webs = session.services.webs ?? []
  return webs.length ? webs.join('、') : '—'
}

function forwardsOf(session: ClientSession) {
  const list = session.services.forwards ?? []
  return list.length
    ? list.map((f) => `${f.protocol} ${f.remotePort} → ${f.localIp}:${f.localPort}`).join('；')
    : '—'
}

function p2pOf(session: ClientSession) {
  const ports = session.services.p2pPorts ?? []
  return ports.length ? ports.join('、') : '—'
}

export function OnlineClients() {
  const summary = useResource(() => api.system.summary(), 10000)
  const data = summary.data

  return (
    <section className="flex min-w-0 flex-col gap-4">
      <PageTitle
        title="在线客户端"
        desc="已登录并保持心跳的客户端，按登录账号归组，展开可看每台设备当前打开的 Web 站点、端口转发、P2P 共享端口与 L3 虚拟 IP。"
        action={
          <>
            <Badge tone="info">在线用户 {data?.usersOnline ?? '—'}</Badge>
            <Badge tone="info">在线客户端 {data?.clientsOnline ?? '—'}</Badge>
            <Button variant="outline" onClick={summary.refresh}>
              <RefreshCw />
              刷新
            </Button>
          </>
        }
      />

      <StatusBar error={summary.error} refreshedAt={summary.refreshedAt} />

      {(data?.users ?? []).length === 0 ? (
        <Panel title="在线客户端">
          <Empty>当前没有在线客户端。客户端登录后会在此显示。</Empty>
        </Panel>
      ) : (
        (data?.users ?? []).map((user) => (
          <Panel key={user.subject} title={`账号 ${user.subject} · ${user.clients} 台在线`}>
            <Table
              rows={user.sessions}
              columns={[
                {
                  key: 'device',
                  header: '设备 ID',
                  mono: true,
                  render: (x) => dash(x.deviceId ?? ''),
                },
                {
                  key: 'remote',
                  header: '来源 IP',
                  mono: true,
                  render: (x) => dash(x.remoteIp),
                },
                { key: 'webs', header: 'Web 站点', render: (x) => websOf(x) },
                { key: 'forwards', header: '端口转发', mono: true, render: (x) => forwardsOf(x) },
                { key: 'p2p', header: 'P2P 共享端口', render: (x) => p2pOf(x) },
                {
                  key: 'l3',
                  header: 'L3 地址',
                  mono: true,
                  render: (x) => (x.services.l3Address ? <Mono>{x.services.l3Address}</Mono> : '—'),
                },
              ]}
              rowKey={(x) => `${x.deviceId ?? x.remoteIp}`}
            />
          </Panel>
        ))
      )}

      <Hint>
        数据来自节点实时会话：Web 站点与端口转发取自已建立的隧道控制会话；P2P 共享端口取自正在中继的共享通道；
        L3 地址取自云 mesh 在线名册（登录并持续心跳即计入）。只登录、没跑任何业务的客户端也会出现在这里。
      </Hint>
    </section>
  )
}
