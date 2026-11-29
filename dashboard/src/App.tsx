import { Navigate, Route, Routes, useNavigate } from 'react-router-dom'
import { lazy, Suspense, useEffect } from 'react'
import type { ReactElement } from 'react'
import { authToken, setAuthToken, setUnauthenticatedHandler } from './api/client'
import { Layout } from './components/Layout'
import { Overview } from './pages/Overview'
import { Login } from './pages/Login'
import { Peers } from './pages/Peers'
import { Grants } from './pages/Grants'
import { Tickets } from './pages/Tickets'
import { Tunnels } from './pages/Tunnels'
import { Access } from './pages/Access'
import { Traffic } from './pages/Traffic'
import { Audit } from './pages/Audit'
import { gatewayPreview } from './api/gateway'

const Gateway = lazy(() => import('./pages/Gateway'))

function Guard({ children, preview = false, cloud = false }: { children: ReactElement; preview?: boolean; cloud?: boolean }) {
  const navigate = useNavigate()
  useEffect(() => {
    setUnauthenticatedHandler(() => {
      setAuthToken('')
      navigate('/login', { replace: true })
    })
  }, [navigate])

  // 网关两页走控制面会话（Cookie + CSRF），不受自托管 JWT 约束；未登录由页面自己给出登录卡。
  if (!authToken() && !preview && !cloud) return <Navigate to="/login" replace />
  return <Layout preview={preview}><Suspense fallback={<p role="status" className="text-sm text-muted-foreground">正在加载…</p>}>{children}</Suspense></Layout>
}

export default function App() {
  return (
    <Routes>
      <Route path="/login" element={<Login />} />
      <Route path="/" element={<Guard><Overview /></Guard>} />
      <Route path="/peers" element={<Guard><Peers /></Guard>} />
      <Route path="/grants" element={<Guard><Grants /></Guard>} />
      <Route path="/tickets" element={<Guard><Tickets /></Guard>} />
      <Route path="/tunnels" element={<Guard><Tunnels /></Guard>} />
      <Route path="/access" element={<Guard><Access /></Guard>} />
      <Route path="/traffic" element={<Guard><Traffic /></Guard>} />
      <Route path="/audit" element={<Guard><Audit /></Guard>} />
      <Route path="/gateway" element={<Navigate to="/gateway/domains" replace />} />
      <Route path="/gateway/domains/:id?" element={<Guard cloud preview={gatewayPreview}><Gateway key="domains" kind="domains" /></Guard>} />
      <Route path="/gateway/tcp-addresses/:id?" element={<Guard cloud preview={gatewayPreview}><Gateway key="tcp-addresses" kind="tcp-addresses" /></Guard>} />
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  )
}
