import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { ArrowRight, Check, ShieldCheck } from 'lucide-react'
import { gatewayPreview, tunnelAccess } from '../api/gateway'
import { useAccount } from '../components/ControlAccount'
import { useBrowserTitle } from '../components/ui'
import { Alert, AlertDescription } from '../components/ui/alert'
import { Button } from '../components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '../components/ui/card'

/**
 * 客户端登录确认的独立落点页：CLI / 桌面端取得的 verifyUrl 直接指向这里。
 * 只做一件事——让工作空间所有者批准一次配对，确认后终端轮询兑换令牌；
 * 下载、教程与其它功能仍在 /client，不与确认流程混在一页。
 */
export default function PairingConfirm() {
  useBrowserTitle('确认客户端登录 · FastTunnel')
  const { tenant } = useAccount()
  const [params] = useSearchParams()
  const pairing = params.get('token')
  const tenantId = tenant?.id ?? (gatewayPreview ? 'preview' : null)
  const owner = gatewayPreview || tenant?.role === 'owner'

  return <main className="mx-auto flex min-h-svh w-full max-w-md flex-col justify-center gap-4 p-4">
    <div className="space-y-1">
      <h1 className="flex items-center gap-2 text-xl font-semibold tracking-tight">
        <span className="flex size-8 items-center justify-center rounded-lg bg-primary text-primary-foreground"><ShieldCheck className="size-4" /></span>
        确认客户端登录
      </h1>
      <p className="text-sm text-muted-foreground">有一台电脑正在通过 FastTunnel 客户端登录你的云账号。</p>
    </div>
    <PairingCard pairing={pairing} tenantId={tenantId} tenantName={tenant?.name ?? null} owner={owner} />
  </main>
}

function PairingCard({ pairing, tenantId, tenantName, owner }: { pairing: string | null; tenantId: string | null; tenantName: string | null; owner: boolean }) {
  const [state, setState] = useState<'idle' | 'busy' | 'done'>('idle')
  const [error, setError] = useState('')

  async function approve() {
    if (!tenantId || !pairing) return
    setState('busy')
    setError('')
    try {
      // 预览模式只演状态流转；真实环境由控制面把挑战绑到工作空间，令牌等客户端兑换时才签发。
      if (!gatewayPreview) await tunnelAccess.approvePairing(tenantId, pairing)
      setState('done')
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '确认失败，请在终端重新发起登录。')
      setState('idle')
    }
  }

  return <Card>
    <CardHeader>
      <CardTitle>确认客户端登录</CardTitle>
      <CardDescription>确认后，这台电脑会登录账号并接入{tenantName ? `「${tenantName}」` : '你的工作空间'}，获得对应的域名与端口能力。</CardDescription>
    </CardHeader>
    <CardContent className="grid gap-3">
      {!pairing ? <Alert variant="destructive"><AlertDescription>链接缺少配对令牌或已失效。请从 FastTunnel 客户端重新发起登录。</AlertDescription></Alert>
        : state === 'done' ? <>
          <p role="status" className="flex items-center gap-2 text-sm"><Check className="size-4 text-emerald-600" />已确认，请回到 FastTunnel 客户端继续。</p>
          <Button asChild variant="outline" className="w-fit"><Link to="/console">前往控制台 <ArrowRight /></Link></Button>
        </>
        : owner && tenantId
          ? <Button className="w-fit" disabled={state === 'busy'} onClick={() => void approve()}>{state === 'busy' ? '正在确认…' : '确认登录'}</Button>
          : <Alert><AlertDescription>{tenantId ? '当前账号在这个工作空间是成员角色，客户端登录需要由所有者确认。' : '请先用拥有工作空间的账号登录，再回到本页确认。'}</AlertDescription></Alert>}
      {error && <Alert variant="destructive"><AlertDescription>{error}</AlertDescription></Alert>}
    </CardContent>
  </Card>
}
