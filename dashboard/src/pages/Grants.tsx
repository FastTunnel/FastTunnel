import { useMemo, useState } from 'react'
import type { ReactNode } from 'react'
import { useSearchParams } from 'react-router-dom'
import { api } from '../api/api'
import type { PeerAccess } from '../api/types'
import { useResource } from '../hooks/useResource'
import { PageTitle } from '../components/Layout'
import { Badge, Empty, Hint, Mono, Panel, StatusBar, Table, prompt, useAction } from '../components/ui'
import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'

interface Row {
  provider: string
  visitor: string
  ports: string
  grantedAt?: string
}

// Radix 的 SelectItem 不允许空字符串 value，用哨兵值代表「未选提供端」，回写 URL 时再映射回空
const ALL_PROVIDERS = 'all'

export function Grants() {
  const [params, setParams] = useSearchParams()
  const peers = useResource(() => api.peers.list(), 30000)
  const grants = useResource(() => api.peers.grants(), 20000)
  const { busy, run } = useAction(() => grants.refresh())

  const enabled = useMemo(() => (peers.data ?? []).filter((peer) => peer.enabled), [peers.data])
  const label = useMemo(() => new Map((peers.data ?? []).map((peer) => [peer.id, peer.name || peer.id])), [peers.data])

  const provider = params.get('provider') ?? ''
  const [picked, setPicked] = useState('')
  const [ports, setPorts] = useState('*')
  const [all, setAll] = useState(false)
  // 没手动选访客时默认给一台不是提供端的设备，少一次点击；换提供端后自动重挑
  const visitor = picked && picked !== provider ? picked : (enabled.find((peer) => peer.id !== provider)?.id ?? '')

  const rows: Row[] = useMemo(() => {
    const source = grants.data ?? []
    const list: Row[] = []
    for (const item of source) {
      if (provider && item.id !== provider) continue
      for (const access of item.serve) {
        list.push({ provider: item.id, visitor: access.peer, ports: access.ports })
      }
    }
    return list
  }, [grants.data, provider])

  const add = async () => {
    if (!provider || !visitor) return
    await run('授权', () => api.peers.allow(provider, visitor, ports.trim() || '*'))
    setPorts('*')
  }

  const drop = async (row: Row) => {
    const answer = await prompt({
      title: `撤销 ${row.visitor} 访问 ${row.provider}？`,
      body: '撤销后进行中的隧道会在服务端下一次复检（最长约 15 秒）时断开。',
      label: '原因（可选，写入审计）',
      optional: true,
      confirmText: '撤销',
      danger: true,
    })
    if (answer.ok) await run('撤销', () => api.peers.disallow(row.provider, row.visitor, answer.value))
  }

  const name = (id: string) => label.get(id) ?? id
  // 设备名默认取主机名，与主体编号相同时不必重复一遍
  const who = (id: string) => (name(id) === id ? id : `${name(id)} · ${id}`)
  const peerLabel = (peer: { id: string; name: string }) =>
    peer.name && peer.name !== peer.id ? `${peer.name}（${peer.id}）` : peer.id

  return (
    <section className="flex min-w-0 flex-col gap-4">
      <PageTitle
        title="P2P 授权"
        desc="默认隔离：台账里的任意两台设备连上服务端也互相不通，只有这里放行过才允许访问。改完不用重启客户端：新增授权最长 1 分钟自行生效，撤销最长 15 秒。"
        action={
          <Button variant="outline" onClick={() => grants.refresh()}>
            刷新
          </Button>
        }
      />

      <Panel title="新增授权">
        <div className="grid gap-3 sm:grid-cols-3 sm:items-end">
          <div className="grid gap-2">
            <Label htmlFor="grant-provider">提供端（被访问）</Label>
            <Select
              value={provider || ALL_PROVIDERS}
              onValueChange={(value) => {
                const next = value === ALL_PROVIDERS ? '' : value
                const nextParams = new URLSearchParams(params)
                if (next) nextParams.set('provider', next)
                else nextParams.delete('provider')
                setParams(nextParams, { replace: true })
                setPicked('')
              }}
            >
              <SelectTrigger id="grant-provider" aria-label="选择提供端">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={ALL_PROVIDERS}>全部设备</SelectItem>
                {enabled.map((peer) => (
                  <SelectItem key={peer.id} value={peer.id}>
                    {peerLabel(peer)}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <div className="grid gap-2">
            <Label htmlFor="grant-visitor">访客（发起访问）</Label>
            <Select value={visitor} onValueChange={setPicked}>
              <SelectTrigger id="grant-visitor" aria-label="选择访客">
                <SelectValue placeholder="选择访客" />
              </SelectTrigger>
              <SelectContent>
                {enabled
                  .filter((peer) => peer.id !== provider)
                  .map((peer) => (
                    <SelectItem key={peer.id} value={peer.id}>
                      {peerLabel(peer)}
                    </SelectItem>
                  ))}
              </SelectContent>
            </Select>
          </div>
          <div className="grid gap-2">
            <Label htmlFor="grant-ports">允许端口</Label>
            <Input
              id="grant-ports"
              value={ports}
              placeholder="* 或 22,80,8000-8100"
              onChange={(event) => setPorts(event.target.value)}
            />
          </div>
          <Button className="w-fit" disabled={!provider || !visitor || busy} onClick={() => void add()}>
            放行
          </Button>
        </div>
        <div className="flex items-start gap-2">
          <Checkbox
            id="all-ports"
            className="mt-0.5"
            checked={all}
            onCheckedChange={(value) => {
              setAll(value === true)
              setPorts(value === true ? '*' : '')
            }}
          />
          <Label htmlFor="all-ports" className="flex flex-wrap items-center gap-1 font-normal text-sm text-muted-foreground">
            全部端口（<Code>*</Code>，同时放开 L3 组网）；写具体端口时访客只能按该端口连
            <Code>提供端ID.ft:端口</Code>
          </Label>
        </div>
        {!provider && <Hint>先选一台提供端。放行后该端口就会作为服务发布出来，客户端不必再写 <Code>Share</Code>；写了 <Code>Share</Code> 的按端口取并集。</Hint>}
      </Panel>

      <StatusBar error={grants.error} refreshedAt={grants.refreshedAt} busy={busy} />

      <Panel title={provider ? `${name(provider)} 的授权（${rows.length}）` : `全部授权（${rows.length}）`}>
        {rows.length === 0 ? (
          <Empty>
            {provider ? (
              <>
                <Badge tone="warn">默认隔离</Badge> 这台设备还没有放行任何访客，谁都连不进来。
              </>
            ) : (
              '台账里还没有任何授权，所有设备之间都不可达。'
            )}
          </Empty>
        ) : (
          <Table
            rows={rows}
            columns={[
              { key: 'provider', header: '提供端', render: (row) => who(row.provider) },
              { key: 'visitor', header: '访客', render: (row) => who(row.visitor) },
              {
                key: 'ports',
                header: '端口',
                render: (row) => (row.ports === '*' ? <Badge tone="info">全部 + L3</Badge> : <Mono>{row.ports}</Mono>),
              },
              { key: 'ops', header: '操作', render: (row) => (
                <div className="flex flex-wrap items-center gap-1">
                  <Button variant="link" size="sm" onClick={() => void drop(row)}>
                    撤销
                  </Button>
                </div>
              ) },
            ]}
            rowKey={(row) => `${row.provider}<-${row.visitor}`}
          />
        )}
      </Panel>

      <Panel title="每台设备的可见性">
        <Table
          rows={(grants.data ?? []).filter((x) => !provider || x.id === provider)}
          columns={[
            { key: 'id', header: '设备', render: (x) => who(x.id) },
            {
              key: 'state',
              header: '状态',
              render: (x) => (x.enabled ? <Badge tone="ok">启用</Badge> : <Badge tone="err">已吊销</Badge>),
            },
            { key: 'serve', header: '对外开放给', render: (x: { serve: PeerAccess[] }) => list(x.serve, name) },
            { key: 'reach', header: '能访问', render: (x: { reach: PeerAccess[] }) => list(x.reach, name) },
          ]}
          rowKey={(x) => x.id}
        />
      </Panel>
      <Hint>
        客户端手写的 <Code>Share</Code> / <Code>Connect</Code> 与云端授权取并集；本地名单只约束那条本地服务自身，
        拦不住走 <Code>提供端ID.ft</Code> 的云端授权通道。
      </Hint>
    </section>
  )
}

function Code({ children }: { children: ReactNode }) {
  return <code className="rounded bg-muted px-1 py-0.5 font-mono text-xs">{children}</code>
}

function list(accesses: PeerAccess[], name: (id: string) => string) {
  if (accesses.length === 0) return <span className="text-muted-foreground">—</span>
  return (
    <div className="flex flex-wrap items-center gap-2">
      {accesses.map((access) => (
        <Badge key={access.peer} tone={access.ports === '*' ? 'info' : 'neutral'}>
          {name(access.peer)}
          {access.ports === '*' ? ' · 全部' : ` · ${access.ports}`}
        </Badge>
      ))}
    </div>
  )
}
