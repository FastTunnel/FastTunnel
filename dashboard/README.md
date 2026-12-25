# React + TypeScript + Vite

## 构建与 SEO 预渲染

`npm run build` 在 `vite build` 之后会用 `vite build --ssr src/entry-server.tsx` 把官网首页预渲染成静态 HTML，
写入 `FastTunnel.Server/dashboard-ui/home.html`。服务端对 `/` 优先返回 `home.html`（不执行 JS 的爬虫也能拿到正文），
`/console`、`/admin` 等路由仍返回 `index.html` 壳页，并附带 `X-Robots-Tag: noindex, nofollow`。

首页的标题、描述、canonical、Open Graph、JSON-LD 写在 `index.html`；`public/robots.txt`、`public/sitemap.xml`、
`public/og-cover.png` 随构建产物一起发布。FAQ 文案在 `src/pages/Home.tsx` 与 `index.html` 的 FAQPage 结构化数据里各有一份，修改时两边同步。

## 公网网关预览

管理台使用 shadcn 官方 [sidebar-01](https://ui.shadcn.com/blocks/sidebar) 的布局结构，配合默认 Neutral 深色主题和 React Router。网关页面使用 shadcn 的表格、表单、弹窗和卡片组件。

在 `dashboard` 目录运行以下命令并设置 `VITE_FT_GATEWAY_PREVIEW = '1'` 后启动 `npm run dev`。`/` 是官网，`/console` 是控制台概览（预览模式下直接进入），域名与 TCP 地址页在 `/domains`、`/tcp-addresses`。

```powershell
npm ci
$env:VITE_FT_GATEWAY_PREVIEW = '1'
npm run dev
```

预览仅在 Vite 开发模式显式启用，示例与改动保存在当前浏览器。生产构建走现有登录保护和 `/v1/domains`、`/v1/tcp-addresses` 控制面接口。开发时联调可用 `FT_GATEWAY_API_TARGET` 指定 `/v1` 代理目标。

This template provides a minimal setup to get React working in Vite with HMR and some Oxlint rules.

Currently, two official plugins are available:

- [@vitejs/plugin-react](https://github.com/vitejs/vite-plugin-react/blob/main/packages/plugin-react) uses [Oxc](https://oxc.rs)
- [@vitejs/plugin-react-swc](https://github.com/vitejs/vite-plugin-react/blob/main/packages/plugin-react-swc) uses [SWC](https://swc.rs/)

## React Compiler

The React Compiler is not enabled on this template because of its impact on dev & build performances. To add it, see [this documentation](https://react.dev/learn/react-compiler/installation).

## Expanding the Oxlint configuration

If you are developing a production application, we recommend enabling type-aware lint rules by installing `tsrs` and editing `.oxlintrc.json`:

```json
{
  "$schema": "./node_modules/oxlint/configuration_schema.json",
  "plugins": ["react", "typescript", "oxc"],
  "options": {
    "typeAware": true
  },
  "rules": {
    "react/rules-of-hooks": "error",
    "react/only-export-components": ["warn", { "allowConstantExport": true }]
  }
}
```

See the [Oxlint rules documentation](https://oxc.rs/docs/guide/usage/linter/rules) for the full list of rules and categories.
