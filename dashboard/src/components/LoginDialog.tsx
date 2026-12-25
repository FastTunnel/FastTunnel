import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { CloudOff, Eye, EyeOff, Loader2, RefreshCw } from 'lucide-react'
import { BrandMark } from './BrandMark'
import { Alert, AlertDescription } from './ui/alert'
import { Button } from './ui/button'
import { Dialog, DialogContent, DialogDescription, DialogTitle } from './ui/dialog'
import { Input } from './ui/input'
import { Label } from './ui/label'
import type { GatewayAccount } from './ControlAccount'

/**
 * 云控制面的登录弹框：官网与 SessionGate 共用。
 *
 * 会话确认中 / 控制面离线都在同一张弹框里给出状态与重试，不再把用户甩去单独的登录页；
 * 登录成功后由外层（官网跳控制台、SessionGate 放行目标页）决定去向，这里只负责提交与报错。
 */
export function LoginDialog({
  open,
  onOpenChange,
  account,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  account: GatewayAccount
}) {
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [reveal, setReveal] = useState(false)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  // 每次重新打开都清掉上一次的错误与密码，邮箱保留方便改错。
  useEffect(() => {
    if (!open) return
    setError('')
    setBusy(false)
    setPassword('')
    setReveal(false)
  }, [open])

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    setBusy(true)
    setError('')
    const message = await account.signIn(email.trim(), password)
    setBusy(false)
    if (message) setError(message)
  }

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="gap-0 overflow-hidden rounded-[28px] border-0 p-0 shadow-[0_44px_120px_-36px_rgba(9,16,12,0.55)] sm:max-w-[430px]">
        <div className="px-7 pb-8 pt-9 sm:px-8">
          <div className="flex items-center justify-center gap-2">
            <BrandMark className="size-7 fill-[#1fc865]" />
            <span className="text-[17px] font-bold tracking-tight text-[#111]">FastTunnel</span>
          </div>
          <DialogTitle className="mt-5 text-center text-[24px] font-bold leading-tight tracking-[-0.02em] text-[#111]">
            {account.phase === 'offline' ? '暂时无法登录' : '登录控制台'}
          </DialogTitle>
          <DialogDescription className="mt-1.5 text-center text-[14px] leading-6 text-[#7a807c]">
            {account.phase === 'offline' ? '登录需要连接控制面服务，请检查服务状态后重试。' : '输入邮箱和密码，登录你的控制台账号'}
          </DialogDescription>

          {account.phase === 'checking' ? (
            <div className="mt-7 flex items-center justify-center gap-2 py-8 text-sm text-[#7a807c]" role="status">
              <Loader2 className="size-4 animate-spin" />
              正在确认登录状态…
            </div>
          ) : account.phase === 'offline' ? (
            <div className="mt-6 grid gap-4">
              <Alert variant="destructive">
                <CloudOff />
                <AlertDescription>
                  <p>{account.message || '控制面暂时不可用，请稍后再试。'}</p>
                  <p className="text-muted-foreground">本地开发请先启动控制面并设置 FT_GATEWAY_API_TARGET。</p>
                </AlertDescription>
              </Alert>
              <Button type="button" variant="outline" className="h-11 w-full rounded-full" onClick={account.reload}>
                <RefreshCw />
                重试
              </Button>
            </div>
          ) : (
            <>
              <form className="mt-6 grid gap-4" onSubmit={submit}>
                <div className="grid gap-1.5">
                  <Label htmlFor="login-email" className="text-[13px] font-medium text-[#333]">
                    邮箱
                  </Label>
                  <Input
                    id="login-email"
                    type="email"
                    inputMode="email"
                    autoComplete="username"
                    placeholder="you@example.com"
                    value={email}
                    autoFocus
                    onChange={(event) => setEmail(event.target.value)}
                    className="h-11 rounded-xl border-black/10 bg-[#f7f7f5] px-3.5 text-[15px] focus-visible:bg-white"
                  />
                </div>
                <div className="grid gap-1.5">
                  <Label htmlFor="login-password" className="text-[13px] font-medium text-[#333]">
                    密码
                  </Label>
                  <div className="relative">
                    <Input
                      id="login-password"
                      type={reveal ? 'text' : 'password'}
                      autoComplete="current-password"
                      placeholder="请输入密码"
                      value={password}
                      onChange={(event) => setPassword(event.target.value)}
                      className="h-11 rounded-xl border-black/10 bg-[#f7f7f5] px-3.5 pr-11 text-[15px] focus-visible:bg-white"
                    />
                    <button
                      type="button"
                      aria-label={reveal ? '隐藏密码' : '显示密码'}
                      onClick={() => setReveal((value) => !value)}
                      className="absolute right-1.5 top-1/2 grid size-8 -translate-y-1/2 place-items-center rounded-lg text-[#8a908c] transition-colors hover:bg-black/[0.05] hover:text-[#111]"
                    >
                      {reveal ? <EyeOff className="size-4" /> : <Eye className="size-4" />}
                    </button>
                  </div>
                </div>
                {error && (
                  <p role="alert" className="rounded-xl bg-destructive/8 px-3.5 py-2.5 text-sm leading-5 text-destructive">
                    {error}
                  </p>
                )}
                <Button
                  type="submit"
                  disabled={busy || !email.trim() || !password}
                  className="mt-1 h-11 w-full rounded-full text-[15px] font-semibold"
                >
                  {busy ? (
                    <>
                      <Loader2 className="animate-spin" />
                      正在登录…
                    </>
                  ) : (
                    '登录'
                  )}
                </Button>
              </form>
              <p className="mt-5 text-center text-sm text-[#7a807c]">
                还没有账号？
                <Link
                  to="/register"
                  onClick={() => onOpenChange(false)}
                  className="font-semibold text-[#111] underline-offset-4 transition-colors hover:text-[#12b76a] hover:underline"
                >
                  注册体验
                </Link>
              </p>
              <p className="mt-3 text-center text-[11.5px] leading-5 text-[#9aa09c]">
                本站仅作功能演示与体验，不涉及任何收费服务
              </p>
            </>
          )}
        </div>
      </DialogContent>
    </Dialog>
  )
}
