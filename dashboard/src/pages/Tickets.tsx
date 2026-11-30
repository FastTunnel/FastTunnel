import { useState } from 'react'
import { timeOf, untilOf } from '../api/client'
import { api } from '../api/api'
import type { IssuedTicket } from '../api/types'
import { useResource } from '../hooks/useResource'
import { PageTitle } from '../components/Layout'
import { CopyValue, copyText } from '../components/CopyValue'
import { Button } from '../components/ui/button'
import { Input } from '../components/ui/input'
import { Label } from '../components/ui/label'
import { Badge, Hint, Mono, Panel, StatusBar, Table, toast, useAction } from '../components/ui'

export function Tickets() {
  const tickets = useResource(() => api.peers.tickets(), 20000)
  const { busy, run } = useAction(() => tickets.refresh())
  const [name, setName] = useState('')
  const [minutes, setMinutes] = useState('60')
  const [issued, setIssued] = useState<IssuedTicket | null>(null)

  // 入网码自包含节点地址与证书指纹：设备端只需要运行 p2p-enroll 并粘贴这一串码。
  const enrollCommand = (code: string) => `FastTunnel.Client p2p-enroll ${code}`

  const create = async () => {
    const mins = Number(minutes)
    if (!Number.isFinite(mins) || mins < 1 || mins > 10080) {
      toast('有效分钟数应为 1–10080', 'warn')
      return
    }
    await run('签发', async () => {
      const result = await api.peers.createTicket(name.trim(), mins)
      setIssued(result)
    })
    setName('')
  }

  return (
    <section className="flex min-w-0 flex-col gap-4">
      <PageTitle
        title="入网码"
        desc="一次性入网码：客户端用它换来长期凭据，用过即废。明文码只在这里出现一次，服务端只保存指纹。"
        action={
          <Button variant="outline" size="sm" onClick={() => tickets.refresh()}>
            刷新
          </Button>
        }
      />

      <Panel title="签发一个新码">
        <div className="grid gap-3 sm:grid-cols-[1fr_1fr_auto] sm:items-end">
          <div className="grid gap-2">
            <Label htmlFor="ticket-name">备注名（可选）</Label>
            <Input
              id="ticket-name"
              value={name}
              placeholder="例如 家里 NAS / 办公室笔电"
              onChange={(event) => setName(event.target.value)}
            />
          </div>
          <div className="grid gap-2">
            <Label htmlFor="ticket-minutes">有效分钟数</Label>
            <Input
              id="ticket-minutes"
              value={minutes}
              inputMode="numeric"
              onChange={(event) => setMinutes(event.target.value)}
              onKeyDown={(event) => event.key === 'Enter' && void create()}
            />
          </div>
          <Button disabled={busy} onClick={() => void create()}>
            签发
          </Button>
        </div>
        <Hint>
          码没被用又过期了会自动从台账消失，不必手工清理。建议按「够用就好」给短时效，例如现场扫码入网给 10 分钟。
        </Hint>
      </Panel>

      {issued && (
        <Panel
          title="新入网码（只显示这一次）"
          action={
            <div className="flex items-center gap-2">
              <Button variant="outline" size="sm" onClick={() => void copyText(issued.code)}>
                只复制码
              </Button>
              <Button variant="link" size="sm" onClick={() => setIssued(null)}>
                我已保存
              </Button>
            </div>
          }
        >
          <CopyValue label="复制完整命令" value={enrollCommand(issued.code)} showLabel />
          <Hint>
            在要入网的设备上运行上面这条命令（或只运行 <Mono>FastTunnel.Client p2p-enroll</Mono> 后粘贴这串码）就完成入网——
            码里已带上节点地址和证书指纹，不需要填任何东西。这台设备是你自己的就直接照做，是别人的就把码发给对方。
            到期时间 {timeOf(issued.expires)}（{untilOf(issued.expires)}后失效）。关闭本面板后无法再次查看，只能重新签发。
          </Hint>
        </Panel>
      )}

      <StatusBar error={tickets.error} refreshedAt={tickets.refreshedAt} busy={busy} />

      <Panel title={`待用入网码（${tickets.data?.length ?? 0}）`}>
        <Table
          rows={tickets.data ?? []}
          columns={[
            { key: 'name', header: '备注', render: (t) => t.name || <span className="text-muted-foreground">未命名</span> },
            { key: 'created', header: '签发时间', render: (t) => timeOf(t.createdAt) },
            {
              key: 'expires',
              header: '到期',
              render: (t) => {
                const expired = new Date(t.expires).getTime() < Date.now()
                return expired ? <Badge tone="err">已过期</Badge> : `${untilOf(t.expires)}后`
              },
            },
            { key: 'fp', header: '码指纹', mono: true, render: (t) => t.codeFingerprint },
            { key: 'used', header: '使用者', render: (t) => t.usedBy ?? <Badge tone="ok">未使用</Badge> },
          ]}
          rowKey={(t) => t.id}
        />
      </Panel>
      <Hint>列表只含指纹，明文码服务端从不落盘，因此忘记只能重新签发。</Hint>
    </section>
  )
}
