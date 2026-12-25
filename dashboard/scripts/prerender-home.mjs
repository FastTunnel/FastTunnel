// 把官网首页在构建时渲染成静态 HTML，写到 dashboard-ui/home.html。
// 服务端对 `/` 优先返回 home.html（见 FastTunnel.Server/Startup.cs），
// 这样不执行 JS 的爬虫也能拿到完整的首页正文；/console、/admin 等其他路由仍用 index.html 壳页。
import { readFile, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const here = path.dirname(fileURLToPath(import.meta.url))
const dashboardDir = path.resolve(here, '..')
const outDir = path.resolve(dashboardDir, '../FastTunnel.Server/dashboard-ui')
const ssrEntry = path.join(dashboardDir, 'dist-ssr/entry-server.js')

const { renderHome } = await import(pathToFileURL(ssrEntry).href)
const html = renderHome()

const shellPath = path.join(outDir, 'index.html')
const shell = await readFile(shellPath, 'utf8')
const marker = '<div id="root"></div>'
if (!shell.includes(marker)) {
  throw new Error(`prerender-home: ${shellPath} 里找不到 ${marker}，无法注入预渲染内容`)
}

// 用函数替换，避免渲染结果里的 `$&` 等字符被 String.replace 当成替换模式。
const home = shell.replace(marker, () => `<div id="root">${html}</div>`)
await writeFile(path.join(outDir, 'home.html'), home, 'utf8')
console.log(`prerender-home: 已生成 ${path.join(outDir, 'home.html')}（${html.length} 字符）`)
