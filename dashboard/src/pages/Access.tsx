import { useState } from 'react'
import { RefreshCw, Trash2 } from 'lucide-react'
import { api } from '../api/api'
import type { AccessGate, AllowPortRule } from '../api/types'
import { useResource } from '../hooks/useResource'
import { PageTitle } from '../components/Layout'
import { Badge, Empty, Hint, Panel, StatusBar, describeError, prompt, toast, useAction } from '../components/ui'
import { Button } from '../components/ui/button'
import { Checkbox } from '../components/ui/checkbox'
import { Input } from '../components/ui/input'
import { Label } from '../components/ui/label'
import { Textarea } from '../components/ui/textarea'

/** 后端 overridden 数组用的是 C# 属性名（PascalCase），前端字段是 camelCase，这里做一次映射。 */
const fieldOf: Record<string, keyof AccessGate> = {
  EnableForward: 'enableForward',
  WebDomain: 'webDomain',
  AllowPorts: 'allowPorts',
  MaxPortsPerClient: 'maxPortsPerClient',
  WebDomainBlacklist: 'webDomainBlacklist',
  WebAllowAccessIps: 'webAllowAccessIps',
  TrustedProxyIps: 'trustedProxyIps',
}

/**
 * 页面只提交「本次改过的项」：显示的取值优先取本地草稿，否则取服务端的有效值。
 * 后端把缺字段理解为「这项不改」，全量提交会把从没碰过的手写配置一并压进覆盖层。
 */
type Draft = Partial<AccessGate>

/** 一行一个（也容忍逗号分隔），粘贴现成名单时不用手工整理。 */
function linesOf(value: string): string[] {
  return value
    .split(/[\n,]/)
    .map((x) => x.trim())
    .filter((x) => x.length > 0)
}

function textOf(value: string[] | null): string {
  return (value ?? []).join('\n')
}

const codeClass = 'rounded bg-muted px-1 py-0.5 font-mono text-xs'

export function Access() {
  const resource = useResource(() => api.access.state())
  const [draft, setDraft] = useState<Draft>({})
  const [portDraft, setPortDraft] = useState<AllowPortRule[] | null>(null)
  const [saving, setSaving] = useState(false)
  const { busy, run } = useAction(() => resource.refresh())

  const state = resource.data
  const effective = state?.effective

  const edit = <K extends keyof AccessGate>(key: K, value: Draft[K]) => setDraft((prev) => ({ ...prev, [key]: value }))

  const shown = <K extends keyof AccessGate>(key: K): AccessGate[K] =>
    (key in draft ? draft[key] : effective?.[key]) as AccessGate[K]

  const overriddenByUi = (key: keyof AccessGate) => !!state?.overridden.some((name) => fieldOf[name] === key)

  const mark = (key: keyof AccessGate) => (overriddenByUi(key) ? <Badge tone="info">管理台设置</Badge> : null)

  const portList: AllowPortRule[] = portDraft ?? effective?.allowPorts ?? []

  const writePorts = (next: AllowPortRule[]) => setPortDraft(next)

  const dirty = Object.keys(draft).length + (portDraft ? 1 : 0)

  const save = async () => {
    const body: Draft = { ...draft }
    if (portDraft) body.allowPorts = portDraft
    if (Object.keys(body).length === 0) return

    // 提示语要用响应里的 reloaded 才能说准「已生效」还是「已落盘待监听回读」，
    // 所以这里不走 useAction 的统一回调
    setSaving(true)
    try {
      const result = await api.access.update(body)
      setDraft({})
      setPortDraft(null)
      toast(result.reloaded ? '闸门已保存并生效' : '闸门已写入覆盖层，配置监听稍后回读', result.reloaded ? 'ok' : 'warn')
      resource.refresh()
    } catch (error) {
      toast(`保存失败：${describeError(error)}`, 'err')
    } finally {
      setSaving(false)
    }
  }

  const reset = () => {
    setDraft({})
    setPortDraft(null)
  }

  const rollback = async () => {
    const answer = await prompt({
      title: '回退到手写配置？',
      body: `删除 ${state?.overrideFile ?? '覆盖层文件'}，管理台改过的闸门全部恢复为 appsettings 里的取值。已在跑的隧道不受影响。`,
      confirmText: '删除覆盖层',
      danger: true,
    })
    if (!answer.ok) return
    if (await run('回退', () => api.access.clear())) reset()
  }

  if (!state || !effective) {
    return (
      <section className="flex min-w-0 flex-col gap-4">
        <PageTitle title="接入配置" desc="服务端准入闸门：允许接什么样的隧道，而不是隧道本身。" />
        <StatusBar loading={resource.loading} error={resource.error} onRetry={resource.refresh} />
      </section>
    )
  }

  return (
    <section className="flex min-w-0 flex-col gap-4">
      <PageTitle
        title="接入配置"
        desc="闸门在客户端登录时判定，保存即生效、不需要重启；已登记的隧道会保留到该客户端断开。"
        action={
          <>
            {state.hasOverride && <Badge tone="info">{state.overridden.length} 项来自管理台</Badge>}
            {!state.reloaded && <Badge tone="warn">热加载待确认</Badge>}
            <Button variant="outline" onClick={resource.refresh}>
              <RefreshCw />
              刷新
            </Button>
          </>
        }
      />

      <StatusBar error={resource.error} refreshedAt={resource.refreshedAt} busy={busy} />

      <Panel title="Web 穿透">
        <div className="grid gap-3 sm:grid-cols-2">
          <div className="grid gap-2">
            <Label htmlFor="access-web-domain">
              Web 根域名（客户端映射为 子域.根域名） {mark('webDomain')}
            </Label>
            <Input
              id="access-web-domain"
              value={(shown('webDomain') as string | null) ?? ''}
              placeholder="ft.example.com"
              onChange={(event) => edit('webDomain', event.target.value)}
            />
          </div>
          <div className="flex items-start gap-2">
            <Checkbox
              id="access-enable-forward"
              className="mt-0.5"
              checked={shown('enableForward') !== false}
              onCheckedChange={(value) => edit('enableForward', value === true)}
            />
            <Label htmlFor="access-enable-forward" className="font-normal text-sm leading-snug">
              允许客户端声明裸 TCP / UDP 端口转发 {mark('enableForward')}
            </Label>
          </div>
        </div>
        <Hint>
          根域名留空 = 关闭 <code className={codeClass}>SubDomain.WebDomain</code> 自动匹配，客户端只能自带 <code className={codeClass}>WWW</code> 域名登记；
          保留后缀（<code className={codeClass}>.localhost</code> / <code className={codeClass}>.local</code> / <code className={codeClass}>.test</code> 等）不能用作根域名。
        </Hint>
      </Panel>

      <Panel
        title="端口转发白名单"
        action={
          <Button
            variant="link"
            size="sm"
            onClick={() => writePorts([...portList, { single: 0, start: 0, end: 0 }])}
            disabled={shown('enableForward') === false}
          >
            添加放行项
          </Button>
        }
      >
        {portList.length === 0 ? (
          <Empty>
            没有放行规则：只要没关闭端口转发，任何公网端口都能被客户端登记。公网节点建议显式放行常用段，把误配挡在登录阶段。
          </Empty>
        ) : (
          <div className="grid gap-2">
            {portList.map((rule, index) => (
              <div className="grid items-end gap-2 sm:grid-cols-[1fr_1fr_1fr_auto]" key={index}>
                <div className="grid gap-2">
                  <Label htmlFor={`port-single-${index}`}>单端口（0 = 不使用）</Label>
                  <Input
                    id={`port-single-${index}`}
                    className="font-mono text-xs"
                    inputMode="numeric"
                    value={rule.single}
                    onChange={(event) =>
                      writePorts(
                        portList.map((x, i) => (i === index ? { ...x, single: Number(event.target.value) || 0 } : x)),
                      )
                    }
                  />
                </div>
                <div className="grid gap-2">
                  <Label htmlFor={`port-start-${index}`}>起始</Label>
                  <Input
                    id={`port-start-${index}`}
                    className="font-mono text-xs"
                    inputMode="numeric"
                    value={rule.start}
                    onChange={(event) =>
                      writePorts(
                        portList.map((x, i) => (i === index ? { ...x, start: Number(event.target.value) || 0 } : x)),
                      )
                    }
                  />
                </div>
                <div className="grid gap-2">
                  <Label htmlFor={`port-end-${index}`}>结束</Label>
                  <Input
                    id={`port-end-${index}`}
                    className="font-mono text-xs"
                    inputMode="numeric"
                    value={rule.end}
                    onChange={(event) =>
                      writePorts(
                        portList.map((x, i) => (i === index ? { ...x, end: Number(event.target.value) || 0 } : x)),
                      )
                    }
                  />
                </div>
                <Button variant="ghost" size="icon-sm" aria-label="删除该放行项" onClick={() => writePorts(portList.filter((_, i) => i !== index))}>
                  <Trash2 />
                </Button>
              </div>
            ))}
          </div>
        )}
        <div className="grid gap-3 sm:grid-cols-2">
          <div className="grid gap-2">
            <Label htmlFor="access-max-ports">
              每主体最多占用端口数 {mark('maxPortsPerClient')}
            </Label>
            <Input
              id="access-max-ports"
              inputMode="numeric"
              value={String(shown('maxPortsPerClient') ?? 0)}
              onChange={(event) => edit('maxPortsPerClient', Number(event.target.value) || 0)}
            />
          </div>
        </div>
        <Hint>
          单条规则填「单端口」或「起始 + 结束」其中一种，0 表示该项不使用；端口数填 0 表示不限制。
          控制端口 <b>{state.binPort}</b> 由服务端自己监听，放行段覆盖到它只会收到提示。
        </Hint>
      </Panel>

      <Panel title="域名与来源限制">
        <div className="grid gap-3">
          <div className="grid gap-2">
            <Label htmlFor="access-domain-blacklist">
              自定义域名黑名单（客户端 WWW 不得登记） {mark('webDomainBlacklist')}
            </Label>
            <Textarea
              id="access-domain-blacklist"
              rows={3}
              value={textOf(shown('webDomainBlacklist') as string[] | null)}
              placeholder={'一行一个，支持 .后缀 写法\nbank.example.com\n.gov.cn'}
              onChange={(event) => edit('webDomainBlacklist', linesOf(event.target.value))}
            />
          </div>
          <div className="grid gap-2">
            <Label htmlFor="access-allow-ips">
              公网访客 IP 白名单（留空 = 不限制） {mark('webAllowAccessIps')}
            </Label>
            <Textarea
              id="access-allow-ips"
              rows={3}
              value={textOf(shown('webAllowAccessIps') as string[] | null)}
              placeholder={'一行一个 IP 或 CIDR\n203.0.113.7\n192.168.0.0/24'}
              onChange={(event) => edit('webAllowAccessIps', linesOf(event.target.value))}
            />
          </div>
          <div className="grid gap-2">
            <Label htmlFor="access-trusted-proxies">
              可信反向代理（只有它来的请求才采信转发头） {mark('trustedProxyIps')}
            </Label>
            <Textarea
              id="access-trusted-proxies"
              rows={3}
              value={textOf(shown('trustedProxyIps') as string[] | null)}
              placeholder={'一行一个 IP 或 CIDR\n10.0.0.0/8'}
              onChange={(event) => edit('trustedProxyIps', linesOf(event.target.value))}
            />
          </div>
        </div>
        <Hint>
          访客白名单判定的是还原后的真实访客 IP，不是可伪造的 <code className={codeClass}>X-Forwarded-For</code>；
          可信代理写成 <code className={codeClass}>0.0.0.0/0</code> 等于让访客自己填名单，黑名单、审计与封禁都会失真。
        </Hint>
      </Panel>

      <Panel title={`风险提醒（当前生效 ${state.warnings.length}）`}>
        {state.warnings.length === 0 ? (
          <Empty>当前闸门取值没有明显敞口。</Empty>
        ) : (
          <ul className="grid gap-1 text-sm">
            {state.warnings.map((text) => (
              <li className="text-muted-foreground" key={text}>
                · {text}
              </li>
            ))}
          </ul>
        )}
        {dirty > 0 && <Hint>以上按服务端正在生效的取值计算，保存后随新闸门刷新。</Hint>}
      </Panel>

      <div className="flex flex-wrap items-center gap-2">
        <Hint className="min-w-0 flex-1">
          {dirty > 0
            ? `待提交 ${dirty} 项，未改动的闸门保持服务端原值`
            : state.hasOverride
              ? `覆盖层：${state.overrideFile}`
              : '全部闸门来自手写配置文件，管理台尚未覆盖任何项'}
        </Hint>
        {dirty > 0 && (
          <Button variant="link" size="sm" onClick={reset} disabled={busy || saving}>
            放弃修改
          </Button>
        )}
        <Button onClick={() => void save()} disabled={dirty === 0 || busy || saving}>
          保存
        </Button>
        {state.hasOverride && (
          <Button variant="destructive" onClick={() => void rollback()} disabled={busy || saving}>
            回退到手写配置
          </Button>
        )}
      </div>

      <Hint>
        这里只管服务端准入。Web / TCP / UDP 的具体映射仍由客户端在自己的 <code className={codeClass}>appsettings</code> 里声明，
        登录后出现在「隧道映射」页；P2P 的可达性由「设备台账 + P2P 授权」决定，不占用公网端口。
      </Hint>
    </section>
  )
}
