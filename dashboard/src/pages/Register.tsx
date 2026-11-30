import { useEffect, useRef, useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { RadioTower } from 'lucide-react'
import { ControlError, controlAuth } from '../api/gateway'
import type { VerifyEmailResult } from '../api/gateway'
import { Alert, AlertDescription } from '../components/ui/alert'
import { Button } from '../components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '../components/ui/card'
import { Input } from '../components/ui/input'
import { Label } from '../components/ui/label'
import { useBrowserTitle } from '../components/ui'

/**
 * C 端用户的注册与邮箱激活页（云控制面 SaaS 身份平面）。
 *
 * 走的是控制面 `/v1/auth/*`（Cookie + CSRF 会话），与自托管节点 `/admin/login` 的 JWT 登录互不相干；
 * 页面免 Guard，路由挂在 App 顶层，与云登录页 `/login` 同级。
 * 控制面对注册/重发统一返回防枚举文案，页面原样展示接口给的 message，不额外声称邮件已送达。
 */

/** 密码口径对齐控制面 Program.cs 的 Identity 配置：默认最短 12、要求大小写与数字、不要求特殊字符。 */
const PASSWORD_RULES = '密码至少 12 个字符，需包含大写、小写字母和数字（不要求特殊字符）。'

function errorText(reason: unknown): string {
  if (reason instanceof ControlError) {
    const hint = reason.hint ? ` ${reason.hint}` : ''
    return `${reason.message}（${reason.code}${hint}）`
  }
  return reason instanceof Error ? reason.message : '请求失败'
}

export function Register() {
  useBrowserTitle('FastTunnel 云服务门户')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [confirm, setConfirm] = useState('')
  const [displayName, setDisplayName] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [sentMessage, setSentMessage] = useState('')
  const [needsVerification, setNeedsVerification] = useState(false)

  const submit = async (event: React.FormEvent) => {
    event.preventDefault()
    if (busy) return
    setBusy(true)
    setError('')
    if (confirm && confirm !== password) {
      setError('两次输入的密码不一致')
      setBusy(false)
      return
    }
    try {
      const resp = await controlAuth.register(email.trim(), password, displayName.trim())
      // 接口返回 202 + 防枚举文案；后端按配置决定是否要求邮箱验证，前端据标志显示下一步。
      setNeedsVerification(resp?.requiresVerification === true)
      setSentMessage(resp?.message ?? '注册请求已受理。')
    } catch (reason) {
      setError(errorText(reason))
    } finally {
      setBusy(false)
    }
  }

  return (
    <main className="flex min-h-svh items-center justify-center p-4">
      <Card className="w-full max-w-sm">
        <CardHeader>
          <CardTitle className="flex items-center gap-2">
            <span className="flex size-8 items-center justify-center rounded-lg bg-primary text-primary-foreground">
              <RadioTower className="size-4" />
            </span>
            注册 FastTunnel Cloud
          </CardTitle>
          <CardDescription>
            注册后自动创建个人工作空间；当前部署不要求邮箱验证，注册完即可登录。{PASSWORD_RULES}
          </CardDescription>
        </CardHeader>
        <CardContent>
          {sentMessage ? (
            <div className="grid gap-4">
              <Alert>
                <AlertDescription>{sentMessage}</AlertDescription>
              </Alert>
              {needsVerification ? (
                <p className="text-sm text-muted-foreground">
                  下一步：登录 <strong>{email.trim()}</strong> 的邮箱，点击验证邮件中的链接完成激活。
                  链接有有效期且只能使用一次；若迟迟收不到（该邮箱已注册过时不会再发信），可稍后在激活页重新发送验证邮件。
                </p>
              ) : (
                <p className="text-sm text-muted-foreground">
                  工作空间已就绪，现在可以用 <strong>{email.trim()}</strong> 登录云控制面并签发客户端凭据。
                </p>
              )}
              <div className="flex items-center gap-2 text-sm">
                <Link to="/" className="underline underline-offset-4">前往云控制面</Link>
                <button type="button" className="text-muted-foreground underline underline-offset-4" onClick={() => setSentMessage('')}>
                  再注册一个
                </button>
              </div>
            </div>
          ) : (
            <form className="grid gap-4" onSubmit={submit}>
              <div className="grid gap-2">
                <Label htmlFor="reg-email">邮箱</Label>
                <Input id="reg-email" type="email" autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} required />
              </div>
              <div className="grid gap-2">
                <Label htmlFor="reg-password">密码</Label>
                <Input id="reg-password" type="password" autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} required />
              </div>
              <div className="grid gap-2">
                <Label htmlFor="reg-confirm">确认密码（可选）</Label>
                <Input id="reg-confirm" type="password" autoComplete="new-password" value={confirm} onChange={(e) => setConfirm(e.target.value)} />
              </div>
              <div className="grid gap-2">
                <Label htmlFor="reg-name">显示名（可选）</Label>
                <Input id="reg-name" autoComplete="nickname" value={displayName} onChange={(e) => setDisplayName(e.target.value)} />
              </div>
              {error && (
                <Alert variant="destructive">
                  <AlertDescription>{error}</AlertDescription>
                </Alert>
              )}
              <Button type="submit" disabled={busy || !email || !password}>
                {busy ? '注册中…' : '注册'}
              </Button>
            </form>
          )}
        </CardContent>
      </Card>
    </main>
  )
}

type VerifyState =
  | { kind: 'checking' }
  | { kind: 'done'; result: VerifyEmailResult }
  | { kind: 'failed'; message: string }

/** 路由与验证邮件里的链接路径保持一致（AccountService.ConsoleLink 生成 `/verify-email?token=…`）。 */
export function VerifyEmail() {
  useBrowserTitle('FastTunnel 云服务门户')
  const [params] = useSearchParams()
  const navigate = useNavigate()
  const token = params.get('token') ?? ''
  // 缺令牌属于渲染期就能确定的事实，直接初始化状态，别在 effect 里同步 setState。
  const [state, setState] = useState<VerifyState>(() =>
    token ? { kind: 'checking' } : { kind: 'failed', message: '链接无效：缺少验证令牌，请从邮箱中的链接重新打开。' })
  const [resendEmail, setResendEmail] = useState('')
  const [resendMessage, setResendMessage] = useState('')
  const [resendError, setResendError] = useState('')
  const [resending, setResending] = useState(false)
  // 验证令牌一次性消费：StrictMode 下 effect 会跑两遍，第二次会把好令牌报成「已使用」。
  const consumed = useRef('')

  useEffect(() => {
    if (!token) return
    // 只发一次请求；回调不再设 ignore，否则 StrictMode 重挂载后第一次结果被丢弃、第二次被跳过，页面卡在「正在验证」。
    if (consumed.current === token) return
    consumed.current = token
    controlAuth.verifyEmail(token)
      .then((result) => setState({ kind: 'done', result }))
      .catch((reason) => setState({ kind: 'failed', message: errorText(reason) }))
  }, [token])

  const resend = async () => {
    if (resending || !resendEmail) return
    setResending(true)
    setResendError('')
    try {
      const resp = await controlAuth.resendVerification(resendEmail.trim())
      setResendMessage(resp?.message ?? '请求已受理。')
    } catch (reason) {
      setResendError(errorText(reason))
    } finally {
      setResending(false)
    }
  }

  return (
    <main className="flex min-h-svh items-center justify-center p-4">
      <Card className="w-full max-w-sm">
        <CardHeader>
          <CardTitle>激活账号</CardTitle>
          <CardDescription>正在通过验证邮件中的链接激活邮箱并开通工作空间。</CardDescription>
        </CardHeader>
        <CardContent className="grid gap-4">
          {state.kind === 'checking' && <p className="text-sm text-muted-foreground" role="status">正在验证…</p>}

          {state.kind === 'done' && (
            <>
              <Alert>
                <AlertDescription>
                  {state.result.message ?? '邮箱已验证'}
                  {state.result.tenantSlug && `，工作空间「${state.result.tenantSlug}」已${state.result.firstTime ? '创建' : '就绪'}。`}
                </AlertDescription>
              </Alert>
              <p className="text-sm text-muted-foreground">
                {state.result.session ? '本次验证已建立控制面会话，' : ''}下一步：前往云控制面，如未自动登录请使用该邮箱与注册密码登录。
              </p>
              <Button onClick={() => navigate('/')}>前往云控制面</Button>
            </>
          )}

          {state.kind === 'failed' && (
            <>
              <Alert variant="destructive">
                <AlertDescription>{state.message}</AlertDescription>
              </Alert>
              <div className="grid gap-2">
                <Label htmlFor="act-resend-email">重新发送验证邮件</Label>
                <div className="flex gap-2">
                  <Input
                    id="act-resend-email"
                    type="email"
                    autoComplete="username"
                    placeholder="注册时使用的邮箱"
                    value={resendEmail}
                    onChange={(e) => setResendEmail(e.target.value)}
                  />
                  <Button variant="outline" disabled={resending || !resendEmail.trim()} onClick={resend}>
                    {resending ? '发送中…' : '重新发送'}
                  </Button>
                </div>
                {resendMessage && <p className="text-sm text-muted-foreground">{resendMessage}</p>}
                {resendError && <p className="text-sm text-destructive" role="alert">{resendError}</p>}
              </div>
            </>
          )}
        </CardContent>
      </Card>
    </main>
  )
}
