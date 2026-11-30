import { useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { Search } from 'lucide-react'
import { agoOf } from '../api/client'
import { api, isBanActive } from '../api/api'
import { useResource } from '../hooks/useResource'
import { PageTitle } from '../components/Layout'
import { Badge, Empty, Hint, Mono, Panel, StatusBar, Table, prompt, toast, useAction } from '../components/ui'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'

// 后端枚举按数字序列化（见 api/types.ts）：BanSubjectType.Account
const SUBJECT_ACCOUNT = 2

export function Peers() {
  const peers = useResource(() => api.peers.list(), 20000)
  const grants = useResource(() => api.peers.grants(), 20000)
  const bans = useResource(() => api.abuse.list(), 20000)
  const { busy, run } = useAction(() => {
    peers.refresh()
    bans.refresh()
  })
  const [filter, setFilter] = useState('')

  const grantMap = useMemo(() => new Map((grants.data ?? []).map((x) => [x.id, x])), [grants.data])
  // 台账行内判定：account 主体且阻断生效中（isBanActive 与后端 IsActive 对齐）
  const blockedIds = useMemo(
    () =>
      new Set(
        (bans.data ?? [])
          .filter((x) => x.subjectType === SUBJECT_ACCOUNT && isBanActive(x))
          .map((x) => x.subject.toLowerCase()),
      ),
    [bans.data],
  )
  const rows = (peers.data ?? []).filter((peer) => {
    const text = filter.trim().toLowerCase()
    return !text || peer.id.includes(text) || peer.name.toLowerCase().includes(text)
  })

  const revoke = async (id: string, enabled: boolean) => {
    const answer = await prompt({
      title: enabled ? `吊销设备 ${id}？` : `恢复设备 ${id}？`,
      body: enabled
        ? '凭据立即失效，设备需要重新用入网码兑换才能上线；进行中的隧道会在下一次授权复检时断开。'
        : '沿用原凭据，设备端不需要重新入网。',
      label: '原因（可选，写入审计）',
      optional: true,
      confirmText: enabled ? '吊销' : '恢复',
      danger: enabled,
    })
    if (!answer.ok) return
    await run(enabled ? '吊销' : '恢复', () =>
      enabled ? api.peers.revoke(id, answer.value) : api.peers.restore(id, answer.value),
    )
  }

  const remove = async (id: string) => {
    const answer = await prompt({
      title: `删除设备记录 ${id}`,
      body: '删除后该设备的凭据彻底作废，想再接入必须重新签发入网码。请输入设备 ID 确认。',
      label: '设备 ID',
      confirmText: '删除',
      danger: true,
    })
    if (!answer.ok) return
    if (answer.value.trim().toLowerCase() !== id.toLowerCase()) {
      toast('输入的 ID 与设备不一致，已取消', 'warn')
      return
    }
    await run('删除', () => api.peers.remove(id))
  }

  const block = async (id: string) => {
    const answer = await prompt({
      title: `阻断设备 ${id} 的外网访问？`,
      body: '会立即摘除该设备的映射并断开会话，客户端重连后仍然被拒，直到在这里解封。原因写入审计。',
      label: '原因（可选）',
      optional: true,
      danger: true,
      confirmText: '阻断',
    })
    if (!answer.ok) return
    await run('阻断', () =>
      api.abuse.ban({ subjectType: 'account', subject: id, reason: answer.value, level: 'block' }),
    )
  }

  const unblock = async (id: string) => {
    const answer = await prompt({
      title: `解封设备 ${id}？`,
      body: '移除阻断标记，设备重连即恢复访问。原因写入审计。',
      label: '原因（可选）',
      optional: true,
      confirmText: '解封',
    })
    if (!answer.ok) return
    await run('解封', () => api.abuse.unban('account', id, answer.value))
  }

  return (
    <section className="flex min-w-0 flex-col gap-4">
      <PageTitle
        title="设备台账"
        desc="所有已入网设备。设备只凭一次性入网码换来长期凭据，之后不再改动配置；云端在这里改授权，客户端自动生效。"
        action={
          <div className="flex flex-wrap items-center gap-2">
            <Button asChild variant="outline">
              <Link to="/admin/tickets">签发入网码</Link>
            </Button>
            <Button variant="outline" onClick={() => peers.refresh()}>
              刷新
            </Button>
          </div>
        }
      />

      <Panel title={`设备（${rows.length}）`}>
        <div className="relative min-w-0 sm:max-w-sm">
          <Search className="pointer-events-none absolute top-2.5 left-3 size-4 text-muted-foreground" />
          <Input
            className="pl-9"
            aria-label="按设备过滤"
            placeholder="按设备 ID 或名称过滤"
            value={filter}
            onChange={(event) => setFilter(event.target.value)}
          />
        </div>
        <StatusBar loading={peers.loading} error={peers.error} refreshedAt={peers.refreshedAt} busy={busy} />
        {rows.length === 0 ? (
          <Empty>
            还没有设备入网。到<Link to="/admin/tickets"> 入网码</Link>页签发一个一次性码，
            在要入网的设备上运行 <code className="rounded bg-muted px-1 py-0.5 font-mono text-xs">FastTunnel.Client p2p-enroll</code>
            并粘贴这串码就完成入网——码里自带节点地址，不需要填任何东西。
          </Empty>
        ) : (
          <Table
            rows={rows}
            columns={[
              {
                key: 'name',
                header: '设备',
                render: (peer) => (
                  <>
                    <div>{peer.name || peer.id}</div>
                    <Mono className="block text-muted-foreground">{peer.id}</Mono>
                  </>
                ),
              },
              {
                key: 'state',
                header: '状态',
                render: (peer) => (
                  <div className="flex flex-wrap items-center gap-2">
                    {peer.enabled ? <Badge tone="ok">启用</Badge> : <Badge tone="err">已吊销</Badge>}
                    {blockedIds.has(peer.id.toLowerCase()) && <Badge tone="err">已阻断</Badge>}
                  </div>
                ),
              },
              {
                key: 'serve',
                header: '对外授权',
                render: (peer) => {
                  const grant = grantMap.get(peer.id)
                  if (!grant) return <Badge>—</Badge>
                  return grant.serve.length === 0 ? (
                    <Badge tone="warn">默认隔离</Badge>
                  ) : (
                    <Link to={`/admin/grants?provider=${peer.id}`} className="no-underline">
                      <Badge tone="info">{grant.serve.length} 条</Badge>
                    </Link>
                  )
                },
              },
              {
                key: 'reach',
                header: '可访问',
                render: (peer) => {
                  const grant = grantMap.get(peer.id)
                  const n = grant?.reach.length ?? 0
                  return n === 0 ? <span className="text-muted-foreground">无</span> : <span>{n} 台</span>
                },
              },
              { key: 'seen', header: '最近活跃', render: (peer) => agoOf(peer.lastSeen) },
              { key: 'enrolled', header: '入网时间', render: (peer) => agoOf(peer.enrolledAt) },
              {
                key: 'ops',
                header: '操作',
                render: (peer) => (
                  <div className="flex flex-wrap items-center gap-1">
                    {blockedIds.has(peer.id.toLowerCase()) ? (
                      <Button variant="link" size="sm" onClick={() => void unblock(peer.id)}>
                        解封
                      </Button>
                    ) : (
                      <Button variant="link" size="sm" onClick={() => void block(peer.id)}>
                        阻断
                      </Button>
                    )}
                    <Button variant="link" size="sm" onClick={() => void revoke(peer.id, peer.enabled)}>
                      {peer.enabled ? '吊销' : '恢复'}
                    </Button>
                    <Button variant="link" size="sm" onClick={() => void remove(peer.id)}>
                      删除
                    </Button>
                  </div>
                ),
              },
            ]}
            rowKey={(peer) => peer.id}
          />
        )}
      </Panel>
      <Hint>
        设备 ID 由服务端按主机名推导，是授权与日志里使用的稳定标识；<code className="rounded bg-muted px-1 py-0.5 font-mono text-xs">tokenFingerprint</code> 只是凭据指纹，
        明文 token 在入网那一刻之后服务端就不再保存，也无法找回。
      </Hint>
    </section>
  )
}
