import { useEffect, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { BrandMark } from '@/components/BrandMark'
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
 * 页面免 Guard，路由挂在 App 顶层；登录已收进官网的登录弹框（`/login` 会重定向到 `/?login=1`）。
 * 控制面对注册/重发统一返回防枚举文案，页面原样展示接口给的 message，不额外声称邮件已送达。
 */

/** 密码口径对齐控制面 Program.cs 的 Identity 配置：默认最短 6、要求小写与数字、不要求大写与特殊字符。 */
const PASSWORD_RULES = '密码至少 6 个字符，需包含小写字母和数字（不要求大写与特殊字符）。'

/** 注册 / 激活页共用的居中壳：与官网同款浅灰底 + 品牌行，卡片样式对齐登录弹框。 */
function AuthShell({ children }: { children: ReactNode }) {
  return (
    <main className="relative flex min-h-svh items-center justify-center overflow-hidden bg-[#f7f7f5] p-4 sm:p-6">
      <div
        aria-hidden
        className="pointer-events-none absolute -top-28 left-1/2 h-[420px] w-[min(760px,100%)] -translate-x-1/2 rounded-full bg-[radial-gradient(closest-side,rgba(62,216,125,0.22),transparent)] blur-2xl"
      />
      <div className="relative flex w-full max-w-[430px] flex-col items-center gap-6">
        <Link to="/" className="flex items-center gap-2" aria-label="返回 FastTunnel 官网">
          <BrandMark className="size-7 fill-[#1fc865]" />
          <span className="text-[18px] font-extrabold tracking-[-0.02em] text-[#111]">FastTunnel</span>
        </Link>
        {children}
      </div>
    </main>
  )
}

function errorText(reason: unknown): string {
  if (reason instanceof ControlError) {
    const hint = reason.hint ? ` ${reason.hint}` : ''
    return `${reason.message}（${reason.code}${hint}）`
  }
  return reason instanceof Error ? reason.message : '请求失败'
}

export function Register() {
  useBrowserTitle('FastTunnel')
  const navigate = useNavigate()
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [confirm, setConfirm] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [sentMessage, setSentMessage] = useState('')
  const [needsVerification, setNeedsVerification] = useState(false)
  const [autoLoginFailed, setAutoLoginFailed] = useState(false)

  const submit = async (event: React.FormEvent) => {
    event.preventDefault()
    if (busy) return
    setBusy(true)
    setError('')
    if (confirm !== password) {
      setError('两次输入的密码不一致')
      setBusy(false)
      return
    }
    try {
      const resp = await controlAuth.register(email.trim(), password)
      // 接口返回 202 + 防枚举文案；后端按配置决定是否要求邮箱验证，前端据标志显示下一步。
      const message = resp?.message ?? '注册请求已受理。'
      const verification = resp?.requiresVerification === true
      setNeedsVerification(verification)
      setAutoLoginFailed(false)
      if (!verification) {
        // 免验证模式下注册即激活，直接用刚注册的凭据登录，省掉注册后再手动登录一次。
        try {
          await controlAuth.login(email.trim(), password)
          navigate('/console', { replace: true })
          return
        } catch (loginReason) {
          setAutoLoginFailed(true)
          setSentMessage(`${message} 自动登录未成功：${errorText(loginReason)}。可点击下方「前往登录」手动登录，或换一个邮箱重新注册。`)
          return
        }
      }
      setSentMessage(message)
    } catch (reason) {
      setError(errorText(reason))
    } finally {
      setBusy(false)
    }
  }

  return (
    <AuthShell>
      <Card className="w-full rounded-[28px] border-black/[0.06] shadow-[0_32px_80px_-44px_rgba(14,28,20,0.35)]">
        <CardHeader>
          <CardTitle className="flex items-center gap-2 text-[20px] font-bold">
            注册 FastTunnel
          </CardTitle>
          <CardDescription>
            注册后自动创建个人工作空间并登录；若当前部署开启邮箱验证，需先完成邮箱激活。{PASSWORD_RULES}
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
                  工作空间已就绪，现在可以用 <strong>{email.trim()}</strong> 登录控制台并签发客户端凭据。
                </p>
              )}
              <div className="flex items-center gap-2 text-sm">
                {autoLoginFailed ? (
                  <Link to="/?login=1" className="font-medium text-[#111] underline underline-offset-4">前往登录</Link>
                ) : (
                  <Link to="/console" className="underline underline-offset-4">前往控制台</Link>
                )}
                <button
                  type="button"
                  className="text-muted-foreground underline underline-offset-4"
                  onClick={() => {
                    setSentMessage('')
                    setAutoLoginFailed(false)
                  }}
                >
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
                <Label htmlFor="reg-confirm">确认密码</Label>
                <Input id="reg-confirm" type="password" autoComplete="new-password" value={confirm} onChange={(e) => setConfirm(e.target.value)} required />
              </div>
              {error && (
                <Alert variant="destructive">
                  <AlertDescription>{error}</AlertDescription>
                </Alert>
              )}
              <Button type="submit" disabled={busy || !email || !password || !confirm}>
                {busy ? '注册中…' : '注册并登录'}
              </Button>
            </form>
          )}
          {!sentMessage && (
            <p className="mt-4 text-center text-[13px] text-[#7a807c]">
              已有账号？
              <Link to="/?login=1" className="font-semibold text-[#111] underline-offset-4 transition-colors hover:text-[#12b76a] hover:underline">
                去登录
              </Link>
            </p>
          )}
          <p className="mt-4 text-center text-[11.5px] leading-5 text-[#9aa09c]">
            本站仅作功能演示与体验，不涉及任何收费服务
          </p>
        </CardContent>
      </Card>
    </AuthShell>
  )
}

type VerifyState =
  | { kind: 'checking' }
  | { kind: 'done'; result: VerifyEmailResult }
  | { kind: 'failed'; message: string }

/** 路由与验证邮件里的链接路径保持一致（AccountService.ConsoleLink 生成 `/verify-email?token=…`）。 */
export function VerifyEmail() {
  useBrowserTitle('FastTunnel')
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
    <AuthShell>
      <Card className="w-full rounded-[28px] border-black/[0.06] shadow-[0_32px_80px_-44px_rgba(14,28,20,0.35)]">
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
                {state.result.session ? '本次验证已建立控制面会话，' : ''}下一步：前往控制台，如未自动登录请使用该邮箱与注册密码登录。
              </p>
              <Button onClick={() => navigate('/console')}>前往控制台</Button>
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
    </AuthShell>
  )
}
