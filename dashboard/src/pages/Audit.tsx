import { useState } from 'react'
import { timeOf } from '../api/client'
import { api } from '../api/api'
import { useResource } from '../hooks/useResource'
import { PageTitle } from '../components/Layout'
import { Badge, Empty, Panel, StatusBar, Table } from '../components/ui'
import { Button } from '../components/ui/button'
import { Input } from '../components/ui/input'
import { Label } from '../components/ui/label'

const take = 50

export function Audit() {
  const [skip, setSkip] = useState(0)
  const [host, setHost] = useState('')
  const [action, setAction] = useState('')
  const [draftHost, setDraftHost] = useState('')
  const [draftAction, setDraftAction] = useState('')

  const list = useResource(() => api.abuse.audit(skip, take, host || undefined, action || undefined), 0, [
    skip,
    host,
    action,
  ])

  const search = () => {
    setHost(draftHost.trim())
    setAction(draftAction.trim())
    setSkip(0)
  }

  return (
    <section className="flex min-w-0 flex-col gap-4">
      <PageTitle title="审计日志" desc="谁在什么时候对哪台设备、哪个域名做了什么处置，全部留痕。" />

      <Panel title="检索">
        <div className="grid gap-3 sm:grid-cols-[1fr_1fr_auto] sm:items-end">
          <div className="grid gap-2">
            <Label htmlFor="audit-host">域名</Label>
            <Input
              id="audit-host"
              value={draftHost}
              placeholder="按 host 过滤"
              onChange={(event) => setDraftHost(event.target.value)}
              onKeyDown={(event) => event.key === 'Enter' && search()}
            />
          </div>
          <div className="grid gap-2">
            <Label htmlFor="audit-action">动作</Label>
            <Input
              id="audit-action"
              value={draftAction}
              placeholder="例如 peer.allow、ban.create"
              onChange={(event) => setDraftAction(event.target.value)}
              onKeyDown={(event) => event.key === 'Enter' && search()}
            />
          </div>
          <div className="flex items-center gap-2">
            <Button onClick={search}>查询</Button>
            <Button
              variant="outline"
              onClick={() => {
                setDraftHost('')
                setDraftAction('')
                setHost('')
                setAction('')
                setSkip(0)
              }}
            >
              清空
            </Button>
          </div>
        </div>
        <StatusBar error={list.error} refreshedAt={list.refreshedAt} loading={list.loading} />
      </Panel>

      <Panel
        title={`结果（第 ${Math.floor(skip / take) + 1} 页，每页 ${take} 条）`}
        action={
          <div className="flex items-center gap-2">
            <Button variant="outline" size="sm" disabled={skip === 0} onClick={() => setSkip(Math.max(0, skip - take))}>
              上一页
            </Button>
            <Button variant="outline" size="sm" disabled={(list.data?.length ?? 0) < take} onClick={() => setSkip(skip + take)}>
              下一页
            </Button>
          </div>
        }
      >
        {(list.data ?? []).length === 0 ? (
          <Empty>没有匹配的审计记录。</Empty>
        ) : (
          <Table
            rows={list.data ?? []}
            columns={[
              { key: 'at', header: '时间', width: '170px', render: (x) => timeOf(x.timestamp) },
              { key: 'action', header: '动作', render: (x) => <Badge tone="info">{x.action}</Badge> },
              { key: 'operator', header: '操作人', render: (x) => x.operator ?? '—' },
              { key: 'ip', header: '来源 IP', mono: true, render: (x) => x.clientIp ?? '—' },
              { key: 'host', header: '域名', mono: true, render: (x) => x.host ?? '—' },
              { key: 'detail', header: '详情', render: (x) => <span className="break-all">{x.detail ?? x.path ?? '—'}</span> },
            ]}
            rowKey={(x) => `${x.timestamp}|${x.action}|${x.detail ?? ''}`}
          />
        )}
      </Panel>
    </section>
  )
}
