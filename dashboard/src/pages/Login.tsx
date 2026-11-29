import { useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { RadioTower } from 'lucide-react'
import { setAuthToken } from '../api/client'
import { api } from '../api/api'
import { describeError, Toaster, toast } from '../components/ui'
import { Alert, AlertDescription } from '../components/ui/alert'
import { Button } from '../components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '../components/ui/card'
import { Input } from '../components/ui/input'
import { Label } from '../components/ui/label'

export function Login() {
  const navigate = useNavigate()
  const [name, setName] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  const submit = async (event: React.FormEvent) => {
    event.preventDefault()
    setBusy(true)
    setError('')
    try {
      const token = await api.login(name.trim(), password)
      if (!token) throw new Error('服务端没有返回令牌')
      setAuthToken(token)
      toast('登录成功')
      navigate('/', { replace: true })
    } catch (err) {
      setError(describeError(err))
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
            FastTunnel 服务端管理台
          </CardTitle>
          <CardDescription>
            使用服务端 <code className="rounded bg-muted px-1 py-0.5 font-mono text-xs">FastTunnel:Api:Accounts</code> 里配置的账号登录。
            设备授权、入网码与流量统计都在云端维护，客户端无需改动配置。
          </CardDescription>
        </CardHeader>
        <CardContent>
          <form className="grid gap-4" onSubmit={submit}>
            <div className="grid gap-2">
              <Label htmlFor="login-name">账号</Label>
              <Input id="login-name" value={name} autoComplete="username" onChange={(e) => setName(e.target.value)} />
            </div>
            <div className="grid gap-2">
              <Label htmlFor="login-password">密码</Label>
              <Input
                id="login-password"
                type="password"
                value={password}
                autoComplete="current-password"
                onChange={(e) => setPassword(e.target.value)}
              />
            </div>
            {error && (
              <Alert variant="destructive">
                <AlertDescription>{error}</AlertDescription>
              </Alert>
            )}
            <Button type="submit" disabled={busy || !name || !password}>
              {busy ? '登录中…' : '登录'}
            </Button>
          </form>
        </CardContent>
      </Card>
      <Toaster />
    </main>
  )
}
