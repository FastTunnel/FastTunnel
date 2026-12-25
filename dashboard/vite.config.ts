import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'
import { defineConfig } from 'vite'
import { fileURLToPath, URL } from 'node:url'

// 管理台与 API 同源：产物落到 FastTunnel.Server/dashboard-ui，由 Startup 挂到站点根路径
// （官网走 /，控制台走 /console 起头，节点管理台走 /admin，路由划分在前端完成）。
// 刻意不放 wwwroot，否则会被 SDK 静态资源清单登记成指纹路由，抢走前端深链。
const apiTarget = process.env.FT_API_TARGET ?? 'http://127.0.0.1:1270'
const gatewayTarget = process.env.FT_GATEWAY_API_TARGET

export default defineConfig({
  base: '/',
  plugins: [react(), tailwindcss()],
  resolve: { alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) } },
  build: {
    outDir: '../FastTunnel.Server/dashboard-ui',
    emptyOutDir: true,
    sourcemap: false,
  },
  server: {
    port: 5173,
    proxy: {
      ...Object.fromEntries(['/api', '/healthz', '/metrics'].map((path) => [path, { target: apiTarget, changeOrigin: true }])),
      ...(gatewayTarget ? { '/v1': { target: gatewayTarget, changeOrigin: true } } : {}),
    },
  },
})
