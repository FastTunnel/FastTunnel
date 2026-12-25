import { renderToString } from 'react-dom/server'
import { MemoryRouter } from 'react-router-dom'
import { Home } from './pages/Home'
import type { GatewayAccount } from './components/ControlAccount'

/** 与浏览器端未登录首次渲染保持一致的访客态，供构建时预渲染官网首页使用。 */
const guestAccount: GatewayAccount = {
  phase: 'checking',
  me: null,
  tenant: null,
  message: '',
  busy: true,
  reload: () => {},
  signIn: async () => '',
  signOut: async () => {},
  selectTenant: () => {},
}

export function renderHome(): string {
  return renderToString(
    <MemoryRouter initialEntries={['/']}>
      <Home account={guestAccount} loginOpen={false} onLoginOpenChange={() => {}} />
    </MemoryRouter>,
  )
}
