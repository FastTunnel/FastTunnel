import { Navigate, Outlet, Route, Routes, useNavigate, useParams } from 'react-router-dom'
import { lazy, Suspense, useEffect } from 'react'
import type { ReactElement } from 'react'
import { authToken, setAuthToken, setUnauthenticatedHandler } from './api/client'
import { SessionGate } from './components/ControlAccount'
import { Layout } from './components/Layout'
import { Portal } from './components/PortalLayout'
import { Overview } from './pages/Overview'
import { Login } from './pages/Login'
import { Register, VerifyEmail } from './pages/Register'
import { ClientCenter } from './pages/Client'
import PairingConfirm from './pages/Pairing'
import PortalOverview from './pages/PortalOverview'
import AccountSecurity from './pages/Account'
import Devices from './pages/Devices'
import { Peers } from './pages/Peers'
import { Grants } from './pages/Grants'
import { Tickets } from './pages/Tickets'
import { Tunnels } from './pages/Tunnels'
import { OnlineClients } from './pages/OnlineClients'
import { Access } from './pages/Access'
import { Traffic } from './pages/Traffic'
import { Audit } from './pages/Audit'

const Gateway = lazy(() => import('./pages/Gateway'))

// Guard 只管自托管 JWT：未登录跳 /admin/login，不再为云页面放行（云页面走 PortalLayout 的控制面会话门）。
function Guard({ children }: { children: ReactElement }) {
  const navigate = useNavigate()
  useEffect(() => {
    setUnauthenticatedHandler(() => {
      setAuthToken('')
      navigate('/admin/login', { replace: true })
    })
  }, [navigate])

  if (!authToken()) return <Navigate to="/admin/login" replace />
  return <Layout>{children}</Layout>
}

// 旧 /gateway/* 书签的客户端重定向，保留详情 id；服务端还会把 /ui/** 一并映射过来。
function LegacyGateway({ kind }: { kind: 'domains' | 'tcp-addresses' }) {
  const { id } = useParams()
  return <Navigate to={id ? `/${kind}/${id}` : `/${kind}`} replace />
}

function Cloud({ kind }: { kind: 'domains' | 'tcp-addresses' }) {
  return (
    <Suspense fallback={<p role="status" className="text-sm text-muted-foreground">正在加载…</p>}>
      <Gateway key={kind} kind={kind} />
    </Suspense>
  )
}

export default function App() {
  return (
    <Routes>
      {/* C 端首页：根 path。/verify-email 的路径名与验证邮件里的链接一致，改这里要同步 AccountService.ConsoleLink。 */}
      {/* 概览作为首页；域名页收归 /domains，深链与旧书签由下方 LegacyGateway 兜住。 */}
      <Route element={<SessionGate><Portal><Outlet /></Portal></SessionGate>}>
        <Route index element={<PortalOverview />} />
        <Route path="/domains/:id?" element={<Cloud kind="domains" />} />
        <Route path="/tcp-addresses/:id?" element={<Cloud kind="tcp-addresses" />} />
        <Route path="/client" element={<ClientCenter />} />
        <Route path="/devices" element={<Devices />} />
        <Route path="/account" element={<AccountSecurity />} />
      </Route>
      {/* 客户端登录确认：CLI 打印的 verifyUrl 直接落这里；独立于首页外壳，未登录时 SessionGate 画裸登录卡，登录后原页继续确认。 */}
      <Route path="/client/pair" element={<SessionGate><PairingConfirm /></SessionGate>} />
      <Route path="/p2p" element={<Navigate replace to="/client?scenario=p2p" />} />
      <Route path="/p2p/l3" element={<Navigate replace to="/client?scenario=l3" />} />
      {/* 登录入口与云页面共用 SessionGate：未登录时它画裸登录卡，已登录时直接放行到首页。 */}
      <Route path="/login" element={<SessionGate><Navigate to="/" replace /></SessionGate>} />
      {/* 注册/激活在控制面会话建立之前访问，必须独立于首页外壳。 */}
      <Route path="/register" element={<Register />} />
      <Route path="/verify-email" element={<VerifyEmail />} />

      {/* 节点管理台：/admin 前缀，自托管 JWT。 */}
      <Route path="/admin/login" element={<Login />} />
      <Route path="/admin" element={<Guard><Overview /></Guard>} />
      <Route path="/admin/peers" element={<Guard><Peers /></Guard>} />
      <Route path="/admin/grants" element={<Guard><Grants /></Guard>} />
      <Route path="/admin/tickets" element={<Guard><Tickets /></Guard>} />
      <Route path="/admin/tunnels" element={<Guard><Tunnels /></Guard>} />
      <Route path="/admin/online" element={<Guard><OnlineClients /></Guard>} />
      <Route path="/admin/access" element={<Guard><Access /></Guard>} />
      <Route path="/admin/traffic" element={<Guard><Traffic /></Guard>} />
      <Route path="/admin/audit" element={<Guard><Audit /></Guard>} />

      {/* 上一版路径的书签：网关页在 /gateway 下，节点页曾裸挂在根下。 */}
      <Route path="/gateway" element={<Navigate to="/domains" replace />} />
      <Route path="/gateway/domains/:id?" element={<LegacyGateway kind="domains" />} />
      <Route path="/gateway/tcp-addresses/:id?" element={<LegacyGateway kind="tcp-addresses" />} />
      <Route path="/peers" element={<Navigate to="/admin/peers" replace />} />
      <Route path="/grants" element={<Navigate to="/admin/grants" replace />} />
      <Route path="/tickets" element={<Navigate to="/admin/tickets" replace />} />
      <Route path="/tunnels" element={<Navigate to="/admin/tunnels" replace />} />
      <Route path="/access" element={<Navigate to="/admin/access" replace />} />
      <Route path="/traffic" element={<Navigate to="/admin/traffic" replace />} />
      <Route path="/audit" element={<Navigate to="/admin/audit" replace />} />

      {/* /admin 下打错的路径留在节点台内，不能被兜底甩进首页；其余未知路径回首页入口。 */}
      <Route path="/admin/*" element={<Navigate to="/admin" replace />} />
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  )
}
