import { useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import { Link } from 'react-router-dom'
import {
  Activity,
  ArrowRight,
  ArrowUp,
  ArrowUpRight,
  Check,
  CircleCheck,
  CircleHelp,
  Download,
  Globe2,
  Info,
  Layers,
  LayoutDashboard,
  Lock,
  Menu,
  Monitor,
  MonitorSmartphone,
  Network,
  Plus,
  Rocket,
  Route,
  Router,
  Server,
  ShieldCheck,
  Sparkles,
  Terminal,
  X,
} from 'lucide-react'
import type { LucideIcon } from 'lucide-react'
import { BrandMark } from '@/components/BrandMark'
import { LoginDialog } from '@/components/LoginDialog'
import type { GatewayAccount } from '@/components/ControlAccount'
import { useBrowserTitle } from '@/components/ui'
import { cn } from '@/lib/utils'

/**
 * 官网首页（根路径 `/`）。
 *
 * 面向访客介绍 FastTunnel 的能力与上手方式，登录收进弹框（LoginDialog）；
 * 未登录访问控制台深链时，SessionGate 也复用这一页当背景并把弹框默认打开。
 * 视觉参照 qwenwork.cn：纯白 / 浅灰大底、近黑标题 + 绿色强调、胶囊按钮、居中大标题与产品窗口 mock。
 */

const REPO = 'https://github.com/FastTunnel/FastTunnel'
const GITEE_REPO = 'https://gitee.com/Hgui/FastTunnel'
const RELEASES = `${REPO}/releases/latest`

const navLinks = [
  { href: '#features', label: '功能特性' },
  { href: '#scenarios', label: '使用场景' },
  { href: '#quickstart', label: '快速开始' },
  { href: REPO, label: 'GitHub', external: true },
] as const

export interface HomeProps {
  account: GatewayAccount
  loginOpen: boolean
  onLoginOpenChange: (open: boolean) => void
}

/* --------------------------------- 小组件 --------------------------------- */

/** 标题里的绿色胶囊高亮，对应 qwenwork 的「一站式」「一起完成工作」。 */
function Pill({ children }: { children: ReactNode }) {
  return (
    <span className="mx-1 inline-block rounded-full bg-[#26c265] px-4 py-0.5 pb-1 text-white">
      {children}
    </span>
  )
}

function SectionHead({
  icon: Icon,
  eyebrow,
  title,
  desc,
}: {
  icon: LucideIcon
  eyebrow: string
  title: ReactNode
  desc?: ReactNode
}) {
  return (
    <div className="mx-auto max-w-[780px] text-center">
      <span className="inline-flex items-center gap-2.5 text-[#111]">
        <span className="grid size-9 place-items-center rounded-full bg-[#111] text-white">
          <Icon className="size-[18px]" strokeWidth={2} />
        </span>
        <span className="text-[17px] font-semibold tracking-tight">{eyebrow}</span>
      </span>
      <h2 className="mt-4 text-[30px] font-extrabold leading-[1.25] tracking-[-0.025em] text-[#111] sm:text-[38px] md:text-[44px]">
        {title}
      </h2>
      {desc && <p className="mx-auto mt-4 max-w-[660px] text-[15px] leading-7 text-[#6b716d] sm:text-[16px]">{desc}</p>}
    </div>
  )
}

function GitHubMark({ className }: { className?: string }) {
  return (
    <svg aria-hidden="true" viewBox="0 0 24 24" className={className} fill="currentColor">
      <path d="M12 .6a11.4 11.4 0 0 0-3.6 22.2c.57.1.78-.25.78-.55v-2c-3.18.7-3.85-1.35-3.85-1.35-.52-1.32-1.27-1.67-1.27-1.67-1.04-.7.08-.69.08-.69 1.15.08 1.75 1.18 1.75 1.18 1.02 1.75 2.68 1.24 3.33.95.1-.74.4-1.24.72-1.53-2.54-.29-5.2-1.27-5.2-5.63 0-1.24.44-2.26 1.17-3.06-.12-.29-.51-1.45.11-3.02 0 0 .96-.3 3.13 1.17a10.9 10.9 0 0 1 5.7 0c2.18-1.48 3.13-1.17 3.13-1.17.62 1.57.23 2.73.11 3.02.73.8 1.17 1.82 1.17 3.06 0 4.37-2.67 5.33-5.22 5.62.41.35.78 1.05.78 2.12v3.14c0 .3.2.66.79.55A11.4 11.4 0 0 0 12 .6Z" />
    </svg>
  )
}

/** Gitee 官方圆形 G 标，取自 gitee.com 官方 logo-black.svg */
function GiteeMark({ className }: { className?: string }) {
  return (
    <svg aria-hidden="true" viewBox="0 0 89.71 89.71" className={className} fill="none">
      <circle cx="44.8544363" cy="44.8544363" r="44.8544363" fill="#C71D23" />
      <path
        fill="#FFFFFF"
        d="M67.558546,39.8714292 L42.0857966,39.8714292 C40.8627004,39.8720094 39.8710953,40.8633548 39.8701949,42.0864508 L39.8687448,47.623783 C39.867826,48.8471055 40.8592652,49.8390642 42.0825879,49.8393845 C42.0827874,49.8393846 42.0829869,49.8393846 42.0831864,49.8387862 L57.5909484,49.838657 C58.8142711,49.8386283 59.8059783,50.830319 59.8059885,52.0536417 C59.8059885,52.0536479 59.8059885,52.053654 59.8059701,52.0536602 L59.8059701,52.6073539 L59.8059701,52.6073539 L59.8059701,53.161115 C59.8059701,56.8310831 56.8308731,59.80618 53.160905,59.80618 L32.1165505,59.80618 C30.8934034,59.806119 29.9018373,58.8145802 29.9017425,57.5914331 L29.9011625,36.5491188 C29.9008781,32.8791508 32.8758931,29.9039718 36.5458611,29.9038706 C36.5459222,29.9038706 36.5459833,29.9038706 36.5460443,29.9040538 L67.5523638,29.9040538 C68.77515,29.9026795 69.7666266,28.9118177 69.7687593,27.6890325 L69.7721938,22.1516997 C69.774326,20.928378 68.7832423,19.9360642 67.5599198,19.9353054 C67.5594619,19.9353051 67.5590039,19.935305 67.558546,19.9366784 L36.5479677,19.9366784 C27.3730474,19.9366784 19.935305,27.3744208 19.935305,36.549341 L19.935305,67.558546 C19.935305,68.7818687 20.927004,69.7735676 22.1503267,69.7735676 L54.8224984,69.7735676 C63.079746,69.7735676 69.7735676,63.079746 69.7735676,54.8224984 L69.7735676,42.0864509 C69.7735676,40.8631282 68.7818687,39.8714292 67.558546,39.8714292 Z"
      />
    </svg>
  )
}

/* ---------------------------------- 页头 ---------------------------------- */

function Header({ account, onLogin }: { account: GatewayAccount; onLogin: () => void }) {
  const [menuOpen, setMenuOpen] = useState(false)
  const hasSession = account.phase === 'ready'

  return (
    <header className="relative">
      <div className="mx-auto flex h-[64px] max-w-[1240px] items-center gap-3 px-4 sm:px-6 md:h-[72px]">
        <Link
          to="/"
          className="flex shrink-0 items-center gap-2"
          aria-label="返回 FastTunnel 首页"
          onClick={(event) => {
            if (window.location.pathname === '/') {
              event.preventDefault()
              window.scrollTo({ top: 0, behavior: 'smooth' })
            }
          }}
        >
          <BrandMark className="size-[26px] fill-[#1fc865]" />
          <span className="text-[19px] font-extrabold tracking-[-0.02em] text-[#111]">FastTunnel</span>
        </Link>

        <nav aria-label="官网导航" className="ml-6 hidden items-center gap-1 lg:flex">
          {navLinks.map((item) =>
            'external' in item && item.external ? (
              <a
                key={item.href}
                href={item.href}
                target="_blank"
                rel="noreferrer"
                className="inline-flex items-center gap-1 rounded-full px-3.5 py-2 text-[14px] text-[#444] transition-colors hover:bg-black/[0.04] hover:text-[#111]"
              >
                {item.label}
                <ArrowUpRight className="size-3.5 text-[#9aa09c]" />
              </a>
            ) : (
              <a
                key={item.href}
                href={item.href}
                className="rounded-full px-3.5 py-2 text-[14px] text-[#444] transition-colors hover:bg-black/[0.04] hover:text-[#111]"
              >
                {item.label}
              </a>
            ),
          )}
        </nav>

        <div className="ml-auto flex items-center gap-1.5 sm:gap-2">
          {hasSession ? (
            <Link
              to="/console"
              className="inline-flex h-10 items-center gap-1.5 rounded-full bg-[#111] px-4 text-[13px] font-medium text-white transition-colors hover:bg-black sm:px-5 sm:text-[14px]"
            >
              进入控制台
              <ArrowUpRight className="size-4" />
            </Link>
          ) : (
            <>
              <button
                type="button"
                onClick={onLogin}
                className="h-10 rounded-full px-3 text-[14px] font-medium text-[#111] transition-colors hover:bg-black/[0.05] sm:px-4"
              >
                登录
              </button>
              <Link
                to="/register"
                className="inline-flex h-10 items-center rounded-full bg-[#111] px-4 text-[13px] font-medium text-white transition-colors hover:bg-black sm:px-5 sm:text-[14px]"
              >
                立即体验
              </Link>
            </>
          )}
          <button
            type="button"
            aria-label={menuOpen ? '关闭导航' : '打开导航'}
            aria-expanded={menuOpen}
            onClick={() => setMenuOpen((value) => !value)}
            className="grid size-10 place-items-center rounded-full text-[#111] transition-colors hover:bg-black/[0.05] lg:hidden"
          >
            {menuOpen ? <X className="size-5" /> : <Menu className="size-5" />}
          </button>
        </div>
      </div>

      {menuOpen && (
        <div className="border-t border-black/[0.06] bg-white px-4 py-3 lg:hidden">
          <nav aria-label="官网导航（移动端）" className="grid gap-1">
            {navLinks.map((item) =>
              'external' in item && item.external ? (
                <a
                  key={item.href}
                  href={item.href}
                  target="_blank"
                  rel="noreferrer"
                  onClick={() => setMenuOpen(false)}
                  className="flex items-center justify-between rounded-xl px-3 py-3 text-[15px] text-[#222] hover:bg-black/[0.04]"
                >
                  {item.label}
                  <ArrowUpRight className="size-4 text-[#9aa09c]" />
                </a>
              ) : (
                <a
                  key={item.href}
                  href={item.href}
                  onClick={() => setMenuOpen(false)}
                  className="rounded-xl px-3 py-3 text-[15px] text-[#222] hover:bg-black/[0.04]"
                >
                  {item.label}
                </a>
              ),
            )}
          </nav>
        </div>
      )}

    </header>
  )
}

/* ---------------------------------- Hero ---------------------------------- */

function HeroWindow() {
  const sidebar = [
    { icon: LayoutDashboard, label: '概览', active: true },
    { icon: Rocket, label: '快速上手' },
    { icon: MonitorSmartphone, label: '客户端管理' },
    { icon: Globe2, label: '域名' },
    { icon: Router, label: 'TCP 地址' },
  ]
  const stats = [
    { label: '域名', value: '3', hint: '3 个在线' },
    { label: 'TCP 地址', value: '2', hint: '2 个在线' },
    { label: '待处理', value: '0', hint: '全部正常' },
  ]

  return (
    <div className="relative overflow-hidden rounded-[22px] border border-black/[0.07] bg-white text-left shadow-[0_48px_120px_-48px_rgba(14,28,20,0.4),0_12px_32px_-16px_rgba(14,28,20,0.12)]">
      <div className="flex h-11 items-center gap-2 border-b border-black/[0.06] bg-[#fbfbfa] px-4">
        <span className="size-2.5 rounded-full bg-[#ff5f57]" />
        <span className="size-2.5 rounded-full bg-[#febc2e]" />
        <span className="size-2.5 rounded-full bg-[#28c840]" />
        <div className="mx-auto flex h-6 w-[240px] max-w-[55%] items-center justify-center gap-1.5 rounded-md bg-black/[0.05] text-[11px] text-[#7a807c]">
          <Lock className="size-3" />
          fasttunnel.cn/console
        </div>
        <span className="hidden w-10 sm:block" />
      </div>

      <div className="flex h-[388px] sm:h-[432px]">
        <aside className="hidden w-[184px] shrink-0 flex-col gap-0.5 border-r border-black/[0.05] bg-[#fbfbfa] p-3 sm:flex">
          <div className="mb-2 flex items-center gap-2 px-2 py-1.5">
            <BrandMark className="size-4 fill-[#1fc865]" />
            <span className="text-[12px] font-bold text-[#111]">FastTunnel</span>
          </div>
          {sidebar.map((item) => (
            <span
              key={item.label}
              className={cn(
                'flex h-9 items-center gap-2.5 rounded-xl px-2.5 text-[12px]',
                item.active ? 'bg-[#eaeaea] font-medium text-[#111]' : 'text-[#666]',
              )}
            >
              <item.icon className="size-4 shrink-0" strokeWidth={1.75} />
              {item.label}
            </span>
          ))}
          <div className="mt-auto flex items-center gap-2 rounded-xl px-2.5 py-2 text-[11px] text-[#8a908c]">
            <span className="size-6 rounded-full bg-[#eafaf0] text-center text-[11px] font-semibold leading-6 text-[#0f8a4c]">个</span>
            个人工作空间
          </div>
        </aside>

        <div className="min-w-0 flex-1 p-4 sm:p-6">
          <div className="flex items-center justify-between gap-3">
            <div>
              <p className="text-[11px] text-[#8a908c]">控制台 / 概览</p>
              <h3 className="mt-0.5 text-[17px] font-bold tracking-tight text-[#111] sm:text-[20px]">概览</h3>
            </div>
            <span className="inline-flex h-8 shrink-0 items-center gap-1 rounded-full bg-[#3ed87d] px-3.5 text-[11px] font-semibold text-[#06210f]">
              快速上手
              <ArrowRight className="size-3" />
            </span>
          </div>

          <div className="mt-4 grid grid-cols-3 gap-2 sm:gap-2.5">
            {stats.map((item) => (
              <div key={item.label} className="rounded-2xl border border-black/[0.06] bg-white px-3 py-2.5 sm:px-3.5 sm:py-3">
                <p className="text-[10px] text-[#8a908c] sm:text-[11px]">{item.label}</p>
                <p className="mt-0.5 text-[20px] font-bold leading-none tracking-tight text-[#111] sm:text-[24px]">{item.value}</p>
                <p className="mt-1 text-[10px] text-[#9aa09c]">{item.hint}</p>
              </div>
            ))}
          </div>

          <div className="mt-3 rounded-2xl border border-black/[0.06] p-3 sm:mt-4 sm:p-4">
            <div className="flex items-center justify-between">
              <p className="text-[12px] font-semibold text-[#111]">公网入口</p>
              <span className="text-[11px] text-[#8a908c]">3 个在线</span>
            </div>
            <ul className="mt-2.5 grid gap-2">
              {[
                { icon: Globe2, name: 'demo.fasttunnel.cn', meta: '开发域名 · 自动 HTTPS', badge: 'HTTPS' },
                { icon: Globe2, name: 'app.example.com', meta: '自带域名 · 证书已部署', badge: 'HTTPS' },
                { icon: Router, name: '1.tcp.fasttunnel.cn:23147', meta: 'TCP 地址 · 默认地域', badge: 'TCP' },
              ].map((row) => (
                <li key={row.name} className="flex items-center gap-2.5 rounded-xl border border-black/[0.05] bg-[#fcfcfb] px-2.5 py-2 sm:px-3">
                  <span className="grid size-7 shrink-0 place-items-center rounded-lg bg-[#eafaf0] text-[#0f8a4c]">
                    <row.icon className="size-3.5" strokeWidth={2} />
                  </span>
                  <div className="min-w-0 flex-1">
                    <p className="truncate font-mono text-[11px] font-medium text-[#111] sm:text-[12px]">{row.name}</p>
                    <p className="mt-0.5 truncate text-[10px] text-[#8a908c] sm:text-[11px]">{row.meta}</p>
                  </div>
                  <span className="hidden shrink-0 items-center gap-1 rounded-full bg-[#eafaf0] px-2 py-0.5 text-[10px] font-medium text-[#0f8a4c] sm:inline-flex">
                    <span className="size-1.5 rounded-full bg-[#22c55e]" />
                    在线
                  </span>
                  <span className="hidden shrink-0 items-center gap-1 rounded-full border border-black/[0.07] bg-white px-2 py-0.5 text-[10px] text-[#555] md:inline-flex">
                    {row.badge === 'HTTPS' && <Lock className="size-2.5" />}
                    {row.badge}
                  </span>
                </li>
              ))}
            </ul>
          </div>
        </div>
      </div>
    </div>
  )
}

function HeroVisual() {
  return (
    <div className="relative mx-auto mt-12 w-full max-w-[1080px] px-4 sm:px-6 md:mt-16">
      <div
        aria-hidden
        className="pointer-events-none absolute left-1/2 top-1/2 -z-10 h-[440px] w-[min(820px,100%)] -translate-x-1/2 -translate-y-1/2 rounded-full bg-[radial-gradient(closest-side,rgba(62,216,125,0.30),transparent)] blur-2xl"
      />
      <div className="relative mx-auto w-full max-w-[900px]">
        <HeroWindow />

        {/* 终端卡片：左下角 */}
        <div className="ft-float absolute -bottom-8 -left-7 hidden w-[236px] -rotate-[3deg] rounded-2xl bg-[#111] p-3.5 text-left text-white shadow-[0_28px_60px_-24px_rgba(0,0,0,0.55)] xl:block">
          <div className="flex items-center gap-1.5">
            <span className="size-2 rounded-full bg-white/25" />
            <span className="size-2 rounded-full bg-white/25" />
            <span className="size-2 rounded-full bg-white/25" />
            <span className="ml-2 text-[10px] text-white/40">Terminal</span>
          </div>
          <pre className="mt-3 font-mono text-[11px] leading-5">
            <span className="text-white/45">$</span> ftc http 3000{'\n'}
            <span className="text-[#5fe59a]">✓</span> 公网地址已就绪{'\n'}
            <span className="text-[#5fe59a]">➜</span> demo.fasttunnel.cn
          </pre>
        </div>

        {/* 证书卡片：右上 */}
        <div className="absolute -right-10 -top-4 hidden w-[210px] rotate-[3deg] rounded-2xl border border-black/[0.06] bg-white p-3.5 text-left shadow-[0_28px_60px_-28px_rgba(14,28,20,0.38)] xl:block">
          <div className="flex items-center gap-2.5">
            <span className="grid size-8 shrink-0 place-items-center rounded-full bg-[#eafaf0] text-[#12b76a]">
              <ShieldCheck className="size-4" />
            </span>
            <div className="min-w-0">
              <p className="text-[12px] font-semibold text-[#111]">HTTPS 证书已签发</p>
              <p className="mt-0.5 text-[10px] text-[#8a908c]">DNS 校验通过 · 自动续期</p>
            </div>
          </div>
        </div>

        {/* 在线设备胶囊：右下 */}
        <div className="ft-float-slow absolute -bottom-8 right-0 hidden -rotate-2 items-center gap-2.5 rounded-full border border-black/[0.06] bg-white py-2 pl-2 pr-4 shadow-[0_20px_44px_-20px_rgba(14,28,20,0.38)] lg:flex">
          <span className="grid size-8 place-items-center rounded-full bg-[#f3f4f3] text-[#111]">
            <MonitorSmartphone className="size-4" />
          </span>
          <div className="text-left">
            <p className="text-[11px] font-semibold text-[#111]">2 台设备在线</p>
            <p className="text-[10px] text-[#8a908c]">Windows · macOS</p>
          </div>
          <span className="ml-1 size-2 rounded-full bg-[#22c55e] shadow-[0_0_0_4px_rgba(34,197,94,0.16)]" />
        </div>
      </div>
    </div>
  )
}

/* -------------------------------- 使用场景 -------------------------------- */

const scenarios = [
  {
    icon: Globe2,
    title: '发布 Web',
    desc: '把本机网站分享成一个公网 HTTPS 链接，平台自动签发并续期证书。',
    cmd: 'ftc http 3000',
  },
  {
    icon: Router,
    title: '公网端口转发',
    desc: '从预留的公网地址访问本机 TCP 或 UDP 服务，SSH、数据库都能用。',
    cmd: 'ftc tcp 20001:22',
  },
  {
    icon: Network,
    title: 'P2P 端口直连',
    desc: '同账号设备共享指定 TCP 端口，UDP 打洞后点对点直连访问。',
    cmd: 'ftc p2p share 3389',
  },
  {
    icon: Route,
    title: 'L3 虚拟网卡组网',
    desc: '同账号设备自动加入个人私网，通过虚拟 IP 互相访问。',
    cmd: 'ftc mesh',
  },
]

function ScenariosSection() {
  return (
    <section id="scenarios" className="scroll-mt-28 bg-white py-20 md:py-28">
      <div className="mx-auto max-w-[1240px] px-5 sm:px-6">
        <SectionHead
          icon={Layers}
          eyebrow="使用场景"
          title={
            <>
              一个客户端，<Pill>四种</Pill>接入方式
            </>
          }
          desc="无论是临时分享一个本地页面，还是长期把内网服务开放给公网，命令行与桌面端都能在几分钟内完成。"
        />
        <div className="mt-12 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
          {scenarios.map((item) => (
            <article
              key={item.title}
              className="group flex flex-col rounded-[24px] border border-black/[0.07] bg-white p-6 transition-all duration-300 hover:-translate-y-1 hover:border-black/[0.12] hover:shadow-[0_24px_60px_-32px_rgba(14,28,20,0.3)]"
            >
              <span className="grid size-11 place-items-center rounded-2xl bg-[#eafaf0] text-[#0f8a4c] transition-colors group-hover:bg-[#111] group-hover:text-[#3ed87d]">
                <item.icon className="size-5" strokeWidth={1.9} />
              </span>
              <h3 className="mt-4 text-[18px] font-bold tracking-tight text-[#111]">{item.title}</h3>
              <p className="mt-2 flex-1 text-[14px] leading-6 text-[#6b716d]">{item.desc}</p>
              <div className="mt-5 flex items-center gap-2 rounded-xl bg-[#f7f7f5] px-3 py-2 font-mono text-[12px] text-[#333]">
                <span className="text-[#9aa09c]">$</span>
                <span className="truncate">{item.cmd}</span>
              </div>
            </article>
          ))}
        </div>
      </div>
    </section>
  )
}

/* ------------------------------ 功能特性：公网接入 ------------------------------ */

function PublicAccessVisual() {
  const domains = [
    { hostname: 'demo.fasttunnel.cn', meta: '开发域名 · 自动 HTTPS', tone: 'ok' as const },
    { hostname: 'app.fasttunnel.cn', meta: '自带域名 · 证书已部署', tone: 'ok' as const },
    { hostname: 'staging.fasttunnel.cn', meta: '平台域名 · 证书签发中', tone: 'pending' as const },
  ]
  const jobs = [
    { icon: CircleCheck, label: '签发证书 · demo.fasttunnel.cn', state: '已完成', ok: true },
    { icon: CircleCheck, label: '检查 DNS · app.fasttunnel.cn', state: '已完成', ok: true },
    { icon: Activity, label: '续期证书 · demo.fasttunnel.cn', state: '排队中', ok: false },
  ]

  return (
    <div className="relative mx-auto mt-12 max-w-[1060px]">
      <div
        aria-hidden
        className="pointer-events-none absolute -inset-x-6 -top-10 -z-10 h-[70%] rounded-[48px] bg-[radial-gradient(60%_60%_at_50%_30%,rgba(62,216,125,0.2),transparent)] blur-2xl"
      />
      <div className="overflow-hidden rounded-[26px] border border-black/[0.07] bg-white text-left shadow-[0_44px_110px_-52px_rgba(14,28,20,0.38)]">
        <div className="grid lg:grid-cols-[1.55fr_1fr]">
          <div className="p-5 sm:p-7">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div>
                <p className="text-[15px] font-bold text-[#111]">公网域名</p>
                <p className="mt-0.5 text-[12px] text-[#8a908c]">配额 已用 3 / 5 · 余 2</p>
              </div>
              <span className="inline-flex h-8 items-center gap-1.5 rounded-full bg-[#111] px-3.5 text-[12px] font-medium text-white">
                <Plus className="size-3.5" />
                新建域名
              </span>
            </div>
            <div className="mt-4 h-1.5 overflow-hidden rounded-full bg-[#f0f1f0]">
              <div className="h-full w-[60%] rounded-full bg-[#3ed87d]" />
            </div>
            <ul className="mt-5 grid gap-2.5">
              {domains.map((row) => (
                <li
                  key={row.hostname}
                  className="flex items-center gap-3 rounded-2xl border border-black/[0.06] bg-[#fcfcfb] px-3.5 py-3"
                >
                  <span className="grid size-9 shrink-0 place-items-center rounded-xl bg-[#eafaf0] text-[#0f8a4c]">
                    <Globe2 className="size-4" />
                  </span>
                  <div className="min-w-0 flex-1">
                    <p className="truncate font-mono text-[12.5px] font-medium text-[#111]">{row.hostname}</p>
                    <p className="mt-0.5 truncate text-[11px] text-[#8a908c]">{row.meta}</p>
                  </div>
                  {row.tone === 'ok' ? (
                    <span className="inline-flex shrink-0 items-center gap-1 rounded-full bg-[#eafaf0] px-2.5 py-1 text-[11px] font-medium text-[#0f8a4c]">
                      <span className="size-1.5 rounded-full bg-[#22c55e]" />
                      在线
                    </span>
                  ) : (
                    <span className="inline-flex shrink-0 items-center gap-1 rounded-full bg-[#fdf4e3] px-2.5 py-1 text-[11px] font-medium text-[#a35f00]">
                      <span className="size-1.5 animate-pulse rounded-full bg-[#e59a2f]" />
                      进行中
                    </span>
                  )}
                  <span className="hidden shrink-0 items-center gap-1 rounded-full border border-black/[0.07] bg-white px-2.5 py-1 text-[11px] text-[#555] sm:inline-flex">
                    <Lock className="size-3" />
                    HTTPS
                  </span>
                </li>
              ))}
            </ul>
          </div>

          <div className="grid content-start gap-4 border-t border-black/[0.06] bg-[#fbfbfa] p-5 sm:p-7 lg:border-l lg:border-t-0">
            <div>
              <p className="text-[13px] font-bold text-[#111]">TCP / UDP 地址</p>
              <div className="mt-3 grid gap-2.5">
                <div className="rounded-2xl border border-black/[0.06] bg-white p-3.5">
                  <div className="flex items-center justify-between gap-2">
                    <span className="truncate font-mono text-[12px] font-medium text-[#111]">1.tcp.fasttunnel.cn:23147</span>
                    <span className="shrink-0 rounded-full bg-[#eafaf0] px-2 py-0.5 text-[10px] font-medium text-[#0f8a4c]">在线</span>
                  </div>
                  <p className="mt-1.5 text-[11px] text-[#8a908c]">默认地域 · TCP 转发 · 已绑定客户端</p>
                </div>
                <div className="rounded-2xl border border-black/[0.06] bg-white p-3.5">
                  <div className="flex items-center justify-between gap-2">
                    <span className="truncate font-mono text-[12px] font-medium text-[#111]">2.tcp.fasttunnel.cn:23148</span>
                    <span className="shrink-0 rounded-full bg-[#eafaf0] px-2 py-0.5 text-[10px] font-medium text-[#0f8a4c]">在线</span>
                  </div>
                  <p className="mt-1.5 text-[11px] text-[#8a908c]">默认地域 · UDP 转发 · 已绑定客户端</p>
                </div>
              </div>
            </div>

            <div className="rounded-2xl border border-black/[0.06] bg-white p-3.5">
              <p className="text-[12px] font-semibold text-[#111]">近期后台作业</p>
              <ul className="mt-2.5 grid gap-2">
                {jobs.map((job) => (
                  <li key={job.label} className="flex items-center justify-between gap-2 text-[11.5px]">
                    <span className="flex min-w-0 items-center gap-1.5 text-[#444]">
                      <job.icon className={cn('size-3.5 shrink-0', job.ok ? 'text-[#22c55e]' : 'text-[#e59a2f]')} />
                      <span className="truncate">{job.label}</span>
                    </span>
                    <span className={cn('shrink-0', job.ok ? 'text-[#9aa09c]' : 'text-[#a35f00]')}>{job.state}</span>
                  </li>
                ))}
              </ul>
            </div>
          </div>
        </div>
      </div>
    </div>
  )
}

function FeaturesSection() {
  return (
    <section id="features" className="scroll-mt-28 bg-[#f7f7f5] py-20 md:py-28">
      <div className="mx-auto max-w-[1240px] px-5 sm:px-6">
        <SectionHead
          icon={Globe2}
          eyebrow="公网接入"
          title={
            <>
              域名和端口，<Pill>开箱即用</Pill>
            </>
          }
          desc="在控制台为工作空间接入公网域名或 TCP / UDP 地址，配额与用量一目了然。DNS 校验、证书签发、续期与端口回收都在后台自动完成，每一步都有作业记录可查。"
        />
        <PublicAccessVisual />
      </div>
    </section>
  )
}

/* ------------------------------ 功能特性：设备互联 ------------------------------ */

function DevicesVisual() {
  const devices = [
    { icon: Monitor, name: 'OFFICE-PC', meta: 'Windows x64 · v3.10.20 · 100.64.0.3', state: 'online' as const },
    { icon: MonitorSmartphone, name: 'Studio-Mac', meta: 'macOS arm64 · v3.10.20 · 100.64.0.2', state: 'online' as const },
    { icon: Server, name: 'nas-box', meta: 'Linux x64 · v3.9.4 · 已撤销', state: 'revoked' as const },
  ]

  return (
    <div className="relative">
      <div
        aria-hidden
        className="pointer-events-none absolute -inset-8 -z-10 rounded-[48px] bg-[radial-gradient(55%_55%_at_60%_40%,rgba(62,216,125,0.2),transparent)] blur-2xl"
      />
      <div className="rounded-[26px] border border-black/[0.07] bg-white p-5 text-left shadow-[0_40px_100px_-48px_rgba(14,28,20,0.35)] sm:p-7">
        <div className="flex items-center justify-between gap-3">
          <div>
            <p className="text-[15px] font-bold text-[#111]">客户端管理</p>
            <p className="mt-0.5 text-[12px] text-[#8a908c]">用同一账号登录过的桌面端与 CLI</p>
          </div>
          <span className="shrink-0 rounded-full bg-[#eafaf0] px-2.5 py-1 text-[11px] font-medium text-[#0f8a4c]">2 台在线</span>
        </div>
        <div className="mt-4 grid gap-2.5">
          {devices.map((device) => (
            <div
              key={device.name}
              className={cn(
                'flex items-center gap-3 rounded-2xl border border-black/[0.06] px-3.5 py-3',
                device.state === 'online' ? 'bg-[#fcfcfb]' : 'bg-[#fafafa] opacity-70',
              )}
            >
              <span
                className={cn(
                  'grid size-9 shrink-0 place-items-center rounded-xl',
                  device.state === 'online' ? 'bg-[#eafaf0] text-[#0f8a4c]' : 'bg-[#f0f1f0] text-[#9aa09c]',
                )}
              >
                <device.icon className="size-4" />
              </span>
              <div className="min-w-0 flex-1">
                <p className="truncate text-[13px] font-semibold text-[#111]">{device.name}</p>
                <p className="mt-0.5 truncate text-[11px] text-[#8a908c]">{device.meta}</p>
              </div>
              {device.state === 'online' ? (
                <span className="inline-flex shrink-0 items-center gap-1 rounded-full bg-[#eafaf0] px-2.5 py-1 text-[11px] font-medium text-[#0f8a4c]">
                  <span className="size-1.5 rounded-full bg-[#22c55e]" />
                  在线
                </span>
              ) : (
                <span className="shrink-0 rounded-full bg-[#f0f1f0] px-2.5 py-1 text-[11px] font-medium text-[#8a908c]">已撤销</span>
              )}
            </div>
          ))}
        </div>

        <div className="mt-4 rounded-2xl bg-[#111] p-4 text-white">
          <div className="flex items-center justify-between text-[11px]">
            <span className="font-mono text-white/50">P2P 端口直连</span>
            <span className="inline-flex items-center gap-1 text-[#5fe59a]">
              <span className="size-1.5 rounded-full bg-[#5fe59a]" />
              直连中
            </span>
          </div>
          <div className="mt-3.5 flex items-center gap-2.5">
            <div className="min-w-0 rounded-xl bg-white/[0.07] px-3 py-2">
              <p className="truncate text-[11px] text-white/50">OFFICE-PC</p>
              <p className="mt-0.5 font-mono text-[11px] text-white/85">:3389</p>
            </div>
            <div className="flex min-w-0 flex-1 items-center gap-1.5">
              <span className="h-px flex-1 bg-gradient-to-r from-transparent to-[#3ed87d]" />
              <span className="shrink-0 rounded-full bg-[#3ed87d] px-2.5 py-0.5 text-[10px] font-semibold text-[#06210f]">P2P</span>
              <span className="h-px flex-1 bg-[#3ed87d]" />
            </div>
            <div className="min-w-0 rounded-xl bg-white/[0.07] px-3 py-2">
              <p className="truncate text-[11px] text-white/50">Studio-Mac</p>
              <p className="mt-0.5 font-mono text-[11px] text-white/85">127.0.0.1</p>
            </div>
          </div>
        </div>
        <p className="mt-3 text-center text-[11px] text-[#8a908c]">同一账号登录，即可共享端口或通过虚拟 IP 互访</p>
      </div>

      <div className="absolute -right-2 -top-4 hidden rotate-3 rounded-full bg-[#3ed87d] px-4 py-2 text-[12px] font-semibold text-[#06210f] shadow-[0_16px_36px_-16px_rgba(62,216,125,0.9)] sm:block">
        UDP 打洞直连
      </div>
    </div>
  )
}

function MeshSection() {
  const points = [
    {
      title: 'P2P 端口直连',
      desc: '在提供端共享本机 TCP 端口，访问端查询后发起 UDP 打洞，用本机入口连接远程服务。',
    },
    {
      title: 'L3 虚拟网卡组网',
      desc: '两台设备加入个人私网后自动创建虚拟网卡，直接使用虚拟 IP 访问 SSH、远程桌面等服务。',
    },
    {
      title: '客户端台账与在线状态',
      desc: '已登录的设备集中列在「客户端管理」，在线状态按心跳刷新，丢失的设备可以随时撤销。',
    },
  ]

  return (
    <section className="bg-white py-20 md:py-28">
      <div className="mx-auto grid max-w-[1240px] items-center gap-12 px-5 sm:px-6 lg:grid-cols-[minmax(0,1fr)_minmax(0,1.05fr)] lg:gap-16">
        <div>
          <span className="inline-flex items-center gap-2.5 text-[#111]">
            <span className="grid size-9 place-items-center rounded-full bg-[#111] text-white">
              <Network className="size-[18px]" strokeWidth={2} />
            </span>
            <span className="text-[17px] font-semibold tracking-tight">设备互联</span>
          </span>
          <h2 className="mt-4 text-[30px] font-extrabold leading-[1.25] tracking-[-0.025em] text-[#111] sm:text-[38px] md:text-[42px]">
            同账号设备，<Pill>连成一张网</Pill>
          </h2>
          <p className="mt-5 max-w-[560px] text-[15px] leading-7 text-[#6b716d] sm:text-[16px]">
            在两台设备上登录同一个 FastTunnel 账号，就能共享指定端口发起 P2P 直连，或者加入个人私网通过虚拟 IP
            互访。不用公网 IP，也不用改路由器。
          </p>
          <ul className="mt-7 grid gap-4">
            {points.map((point) => (
              <li key={point.title} className="flex items-start gap-3">
                <span className="mt-0.5 grid size-6 shrink-0 place-items-center rounded-full bg-[#eafaf0] text-[#0f8a4c]">
                  <Check className="size-3.5" strokeWidth={2.5} />
                </span>
                <div>
                  <p className="text-[15px] font-semibold text-[#111]">{point.title}</p>
                  <p className="mt-1 text-[14px] leading-6 text-[#6b716d]">{point.desc}</p>
                </div>
              </li>
            ))}
          </ul>
        </div>
        <DevicesVisual />
      </div>
    </section>
  )
}

/* -------------------------------- 更多能力 -------------------------------- */

const extras = [
  {
    icon: ShieldCheck,
    title: '自动 HTTPS 证书',
    desc: '平台域名自动签发、部署与续期；自带域名通过 DNS 校验后同样享受自动证书。',
  },
  {
    icon: MonitorSmartphone,
    title: '桌面端 + CLI 双端',
    desc: 'Windows 桌面端把公网隧道、P2P、端口共享与 L3 私网放在一个界面；macOS / Linux 可用命令行客户端。',
  },
  {
    icon: Activity,
    title: '后台作业可观测',
    desc: 'DNS 检查、证书签发、续期与端口回收都是可追踪的作业，失败原因直接可见。',
  },
  {
    icon: Layers,
    title: '多工作空间与配额',
    desc: '一个账号可加入多个工作空间，域名与 TCP 地址的配额和余量清晰可控。',
  },
  {
    icon: Server,
    title: '节点自托管',
    desc: '节点管理台独立部署，管理员可管理账号、隧道、在线客户端与访问控制。',
  },
  {
    icon: Terminal,
    title: '开源可扩展',
    desc: 'Apache-2.0 协议开源，客户端、桌面端与控制面均可自行部署与二次开发。',
  },
]

function ExtrasSection() {
  return (
    <section className="bg-[#f7f7f5] py-20 md:py-28">
      <div className="mx-auto max-w-[1240px] px-5 sm:px-6">
        <SectionHead
          icon={Sparkles}
          eyebrow="更多能力"
          title={
            <>
              真本事，<Pill>还有的是</Pill>
            </>
          }
          desc="从证书生命周期到客户端台账，从多工作空间到自托管节点，把内网穿透需要的细节都补齐。"
        />
        <div className="mt-12 grid gap-4 md:grid-cols-2 lg:grid-cols-3">
          {extras.map((item) => (
            <article
              key={item.title}
              className="rounded-[24px] border border-black/[0.06] bg-white p-6 transition-all duration-300 hover:-translate-y-0.5 hover:shadow-[0_22px_50px_-30px_rgba(14,28,20,0.28)]"
            >
              <span className="grid size-10 place-items-center rounded-xl bg-[#eafaf0] text-[#0f8a4c]">
                <item.icon className="size-[18px]" strokeWidth={2} />
              </span>
              <h3 className="mt-4 text-[17px] font-bold tracking-tight text-[#111]">{item.title}</h3>
              <p className="mt-2 text-[14px] leading-6 text-[#6b716d]">{item.desc}</p>
            </article>
          ))}
        </div>
      </div>
    </section>
  )
}

/* -------------------------------- 快速开始 -------------------------------- */

function TerminalVisual() {
  return (
    <div className="relative">
      <div
        aria-hidden
        className="pointer-events-none absolute -inset-6 -z-10 rounded-[40px] bg-[radial-gradient(60%_60%_at_50%_50%,rgba(62,216,125,0.22),transparent)] blur-2xl"
      />
      <div className="overflow-hidden rounded-[24px] bg-[#111] text-left shadow-[0_44px_100px_-42px_rgba(9,16,12,0.75)]">
        <div className="flex h-11 items-center gap-2 border-b border-white/[0.08] px-4">
          <span className="size-2.5 rounded-full bg-[#ff5f57]" />
          <span className="size-2.5 rounded-full bg-[#febc2e]" />
          <span className="size-2.5 rounded-full bg-[#28c840]" />
          <span className="mx-auto text-[11px] text-white/40">Terminal — ftc</span>
          <span className="rounded-md bg-white/[0.08] px-2 py-0.5 font-mono text-[10px] text-white/50">zsh</span>
        </div>
        <div className="px-5 py-6 font-mono text-[12.5px] leading-7 sm:px-6 sm:text-[13px]">
          <p>
            <span className="text-[#5fe59a]">$</span> <span className="text-white">ftc login</span>
          </p>
          <p className="text-white/40">→ 打开终端打印的网址，在网页点击「确认登录」</p>
          <p>
            <span className="text-[#5fe59a]">✓</span> <span className="text-white/80">已登录，工作空间「个人工作空间」</span>
          </p>
          <p className="mt-4">
            <span className="text-[#5fe59a]">$</span> <span className="text-white">ftc http 3000</span>
          </p>
          <p className="text-white/40">→ 正在分配公网域名并签发证书…</p>
          <p>
            <span className="text-[#5fe59a]">✓</span> <span className="text-white/80">公网地址已就绪</span>
          </p>
          <div className="mt-2.5 inline-flex max-w-full items-center gap-2 rounded-xl bg-white/[0.06] px-3.5 py-2 text-[12.5px] text-[#5fe59a] ring-1 ring-white/10 sm:text-[13px]">
            <Lock className="size-3.5 shrink-0" />
            <span className="truncate">https://demo.fasttunnel.cn</span>
            <ArrowUpRight className="size-3.5 shrink-0 text-white/40" />
          </div>
        </div>
      </div>
      <div className="absolute -bottom-4 -left-3 hidden rotate-[-4deg] items-center gap-2 rounded-full border border-black/[0.06] bg-white px-4 py-2 text-[12px] font-medium text-[#111] shadow-[0_20px_44px_-20px_rgba(14,28,20,0.35)] sm:flex">
        <span className="grid size-6 place-items-center rounded-full bg-[#eafaf0] text-[#0f8a4c]">
          <Check className="size-3.5" strokeWidth={2.5} />
        </span>
        保持终端运行即可持续转发
      </div>
    </div>
  )
}

function QuickStartSection({ onLogin, signedIn }: { onLogin: () => void; signedIn: boolean }) {
  const steps = [
    {
      title: '注册并登录控制台',
      desc: '用邮箱注册账号，自动获得个人工作空间；登录后即可接入域名与公网地址。',
    },
    {
      title: '下载客户端',
      desc: 'Windows 桌面端，或适用于 Windows / macOS / Linux 的命令行客户端，解压即用。',
    },
    {
      title: '一条命令发布服务',
      desc: '客户端登录同一账号后按场景运行发布命令，终端会打印可访问的公网地址。',
    },
  ]

  return (
    <section id="quickstart" className="scroll-mt-28 bg-white py-20 md:py-28">
      <div className="mx-auto max-w-[1240px] px-5 sm:px-6">
        <SectionHead
          icon={Rocket}
          eyebrow="快速开始"
          title={
            <>
              三步，把内网服务<Pill>发布上公网</Pill>
            </>
          }
          desc="不需要公网 IP，也不用配置路由器。注册账号、下载客户端、运行一条命令，剩下的交给 FastTunnel。"
        />

        <div className="mt-12 grid items-center gap-10 lg:grid-cols-[minmax(0,1fr)_minmax(0,1.05fr)] lg:gap-16">
          <div>
            <ol className="relative grid gap-7 before:absolute before:bottom-4 before:left-[19px] before:top-4 before:w-px before:bg-black/[0.08]">
              {steps.map((step, index) => (
                <li key={step.title} className="relative flex items-start gap-4">
                  <span className="relative z-10 grid size-10 shrink-0 place-items-center rounded-full bg-[#111] text-[14px] font-bold text-white ring-4 ring-white">
                    {index + 1}
                  </span>
                  <div className="pt-0.5">
                    <h3 className="text-[17px] font-bold tracking-tight text-[#111]">{step.title}</h3>
                    <p className="mt-1.5 max-w-[440px] text-[14px] leading-6 text-[#6b716d]">{step.desc}</p>
                    {index === 1 && (
                      <div className="mt-3 flex flex-wrap gap-2">
                        {['Windows', 'macOS', 'Linux'].map((name) => (
                          <span
                            key={name}
                            className="inline-flex items-center gap-1.5 rounded-full border border-black/[0.07] bg-[#f7f7f5] px-3 py-1 text-[12px] text-[#333]"
                          >
                            <Download className="size-3 text-[#8a908c]" />
                            {name}
                          </span>
                        ))}
                      </div>
                    )}
                  </div>
                </li>
              ))}
            </ol>

            <div className="mt-9 flex flex-wrap items-center gap-3 pl-14">
              {signedIn ? (
                <Link
                  to="/console"
                  className="inline-flex h-12 items-center gap-1.5 rounded-full bg-[#111] px-6 text-[15px] font-medium text-white transition-colors hover:bg-black"
                >
                  进入控制台
                  <ArrowRight className="size-4" />
                </Link>
              ) : (
                <button
                  type="button"
                  onClick={onLogin}
                  className="inline-flex h-12 items-center gap-1.5 rounded-full bg-[#111] px-6 text-[15px] font-medium text-white transition-colors hover:bg-black"
                >
                  登录控制台
                  <ArrowRight className="size-4" />
                </button>
              )}
              <a
                href={RELEASES}
                target="_blank"
                rel="noreferrer"
                className="inline-flex h-12 items-center gap-2 rounded-full border border-black/[0.12] bg-white px-6 text-[15px] font-medium text-[#111] transition-colors hover:bg-black/[0.04]"
              >
                <Download className="size-4" />
                下载客户端
              </a>
            </div>
          </div>

          <TerminalVisual />
        </div>
      </div>
    </section>
  )
}

/* --------------------------------- 常见问题 --------------------------------- */

// 文案与 index.html 里的 FAQPage 结构化数据保持一致；改动时两边同步。
const faqs = [
  {
    q: 'FastTunnel 是什么？',
    a: 'FastTunnel 是一款 Apache-2.0 开源的内网穿透与安全组网工具，提供 Windows、macOS、Linux 客户端与 Web 控制台，可以把内网服务安全地发布到公网，并让同账号设备 P2P 直连或加入 L3 虚拟私网。',
  },
  {
    q: '没有公网 IP 也能把内网服务发布到公网吗？',
    a: '可以。客户端登录账号后运行 ftc http 3000 或 ftc tcp 20001:22，FastTunnel 会分配公网域名或 TCP/UDP 地址，并自动完成 DNS 校验与 HTTPS 证书签发、续期，不需要公网 IP，也不用修改路由器。',
  },
  {
    q: 'FastTunnel 支持哪些协议和使用场景？',
    a: '支持 HTTP / HTTPS 网站发布、TCP / UDP 端口转发、SSH 与远程桌面访问，以及 P2P 端口直连和 L3 虚拟网卡组网；本地网站、数据库、NAS、远程桌面等内网服务都可以接入。',
  },
  {
    q: 'FastTunnel 是免费开源的吗？可以自己部署吗？',
    a: 'FastTunnel 以 Apache-2.0 协议开源，客户端、桌面端、服务端与控制台都可以自行部署和二次开发；也可以先使用本站演示环境体验，正式使用建议自托管节点。',
  },
  {
    q: '使用 FastTunnel 安全吗？',
    a: '自托管节点时，流量经过你自己的服务器；平台域名自动签发并续期 HTTPS 证书；P2P 组网在 UDP 打洞后点对点直连；已登录设备会集中列在客户端管理里，丢失的设备可以随时撤销。',
  },
]

function FaqSection() {
  return (
    <section id="faq" className="scroll-mt-28 bg-[#f7f7f5] py-20 md:py-28">
      <div className="mx-auto max-w-[1240px] px-5 sm:px-6">
        <SectionHead
          icon={CircleHelp}
          eyebrow="常见问题"
          title={
            <>
              关于内网穿透，<Pill>你可能想知道</Pill>
            </>
          }
          desc="从开源协议、支持的协议到部署方式，把选型前最常被问到的问题一次说清楚。"
        />
        <div className="mx-auto mt-10 grid max-w-[860px] gap-3">
          {faqs.map((faq) => (
            <details
              key={faq.q}
              className="group rounded-2xl border border-black/[0.07] bg-white px-5 py-4 transition-shadow open:shadow-[0_20px_44px_-30px_rgba(14,28,20,0.28)] sm:px-6"
            >
              <summary className="flex cursor-pointer list-none items-center justify-between gap-4 text-[15px] font-semibold text-[#111] sm:text-[16px]">
                {faq.q}
                <span className="grid size-7 shrink-0 place-items-center rounded-full border border-black/[0.08] text-[#6b716d] transition group-open:rotate-45 group-open:border-[#111] group-open:bg-[#111] group-open:text-white">
                  <Plus className="size-3.5" />
                </span>
              </summary>
              <p className="mt-3 max-w-[720px] text-[14px] leading-7 text-[#6b716d]">{faq.a}</p>
            </details>
          ))}
        </div>
      </div>
    </section>
  )
}

/* --------------------------------- 底部 CTA --------------------------------- */

function CtaSection({ onLogin, signedIn }: { onLogin: () => void; signedIn: boolean }) {
  return (
    <section className="bg-white pb-20 md:pb-28">
      <div className="mx-auto max-w-[1240px] px-5 sm:px-6">
        <div className="relative overflow-hidden rounded-[32px] bg-[#111] px-6 py-14 text-center sm:px-10 md:py-20">
          <div aria-hidden className="pointer-events-none absolute -left-24 -top-24 size-[360px] rounded-full bg-[#26c265]/30 blur-[100px]" />
          <div aria-hidden className="pointer-events-none absolute -bottom-32 -right-16 size-[360px] rounded-full bg-[#3ed87d]/25 blur-[110px]" />
          <p className="relative text-[12px] font-semibold uppercase tracking-[0.22em] text-[#5fe59a]">FastTunnel</p>
          <h2 className="relative mx-auto mt-3 max-w-[720px] text-[30px] font-extrabold leading-tight tracking-[-0.02em] text-white sm:text-[40px]">
            把内网服务，安全地放到公网
          </h2>
          <p className="relative mx-auto mt-4 max-w-[540px] text-[15px] leading-7 text-white/60">
            注册即可开通演示工作空间，几分钟内体验你的第一个公网入口。
          </p>
          <div className="relative mt-8 flex flex-wrap items-center justify-center gap-3">
            {signedIn ? (
              <Link
                to="/console"
                className="inline-flex h-12 items-center gap-1.5 rounded-full bg-[#3ed87d] px-7 text-[15px] font-semibold text-[#06210f] transition-colors hover:bg-[#4be089]"
              >
                进入控制台
                <ArrowUpRight className="size-4" />
              </Link>
            ) : (
              <>
                <button
                  type="button"
                  onClick={onLogin}
                  className="inline-flex h-12 items-center gap-1.5 rounded-full bg-[#3ed87d] px-7 text-[15px] font-semibold text-[#06210f] transition-colors hover:bg-[#4be089]"
                >
                  登录控制台
                  <ArrowRight className="size-4" />
                </button>
                <Link
                  to="/register"
                  className="inline-flex h-12 items-center rounded-full border border-white/20 px-7 text-[15px] font-medium text-white transition-colors hover:bg-white/10"
                >
                  注册体验
                </Link>
              </>
            )}
          </div>
        </div>
      </div>
    </section>
  )
}

/* ---------------------------------- 页脚 ---------------------------------- */

type FooterLink =
  | { label: string; to: string }
  | { label: string; href: string; external?: boolean }
  | { label: string; action: 'login' }

function Footer({ onLogin, signedIn }: { onLogin: () => void; signedIn: boolean }) {
  const columns: { title: string; links: FooterLink[] }[] = [
    {
      title: '产品',
      links: [
        { label: '功能特性', href: '#features' },
        { label: '使用场景', href: '#scenarios' },
        { label: '快速开始', href: '#quickstart' },
        { label: '常见问题', href: '#faq' },
        { label: '客户端下载', href: RELEASES, external: true },
      ],
    },
    {
      title: '控制台',
      links: signedIn
        ? [
            { label: '进入控制台', to: '/console' },
            { label: '快速上手', to: '/client' },
            { label: '客户端管理', to: '/devices' },
            { label: '节点管理台', to: '/admin/login' },
          ]
        : [
            { label: '登录', action: 'login' },
            { label: '注册体验', to: '/register' },
            { label: '快速上手', to: '/client' },
            { label: '节点管理台', to: '/admin/login' },
          ],
    },
    {
      title: '资源',
      links: [
        { label: 'GitHub 仓库', href: REPO, external: true },
        { label: 'Gitee 仓库', href: GITEE_REPO, external: true },
        { label: '问题反馈', href: `${REPO}/issues`, external: true },
        { label: 'Apache-2.0 许可', href: `${REPO}/blob/v3/LICENSE`, external: true },
      ],
    },
  ]

  return (
    <footer className="border-t border-black/[0.06] bg-white">
      <div className="mx-auto max-w-[1240px] px-5 py-12 sm:px-6 md:py-16">
        <div className="grid gap-10 md:grid-cols-[minmax(0,1.3fr)_repeat(3,minmax(0,1fr))]">
          <div>
            <Link
              to="/"
              className="flex w-fit items-center gap-2"
              aria-label="返回 FastTunnel 首页"
              onClick={(event) => {
                if (window.location.pathname === '/') {
                  event.preventDefault()
                  window.scrollTo({ top: 0, behavior: 'smooth' })
                }
              }}
            >
              <BrandMark className="size-6 fill-[#1fc865]" />
              <span className="text-[18px] font-extrabold tracking-[-0.02em] text-[#111]">FastTunnel</span>
            </Link>
            <p className="mt-4 max-w-[300px] text-[13.5px] leading-6 text-[#6b716d]">
              开源的内网穿透与安全组网工具。把本机服务发布到公网，让同账号设备随时互联。
            </p>
            <div className="mt-5 flex flex-wrap gap-2">
              {['Apache-2.0 开源', '可自托管', '跨平台'].map((tag) => (
                <span
                  key={tag}
                  className="rounded-full border border-black/[0.07] bg-[#f7f7f5] px-3 py-1 text-[11.5px] text-[#555]"
                >
                  {tag}
                </span>
              ))}
            </div>
          </div>

          {columns.map((column) => (
            <div key={column.title}>
              <p className="text-[13px] font-semibold text-[#111]">{column.title}</p>
              <ul className="mt-4 grid gap-2.5">
                {column.links.map((link) => (
                  <li key={link.label}>
                    {'to' in link ? (
                      <Link to={link.to} className="text-[13.5px] text-[#6b716d] transition-colors hover:text-[#111]">
                        {link.label}
                      </Link>
                    ) : 'href' in link ? (
                      <a
                        href={link.href}
                        {...(link.external ? { target: '_blank', rel: 'noreferrer' } : {})}
                        className="inline-flex items-center gap-1 text-[13.5px] text-[#6b716d] transition-colors hover:text-[#111]"
                      >
                        {link.label}
                        {link.external && <ArrowUpRight className="size-3 text-[#b0b5b2]" />}
                      </a>
                    ) : (
                      <button
                        type="button"
                        onClick={onLogin}
                        className="text-[13.5px] text-[#6b716d] transition-colors hover:text-[#111]"
                      >
                        {link.label}
                      </button>
                    )}
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </div>

        <div id="disclaimer" className="mt-10 rounded-2xl border border-black/[0.06] bg-[#f7f7f5] p-5 text-[12.5px] leading-6 text-[#6b716d]">
          <p className="flex items-center gap-1.5 text-[13px] font-semibold text-[#111]">
            <Info className="size-4 text-[#12b76a]" />
            演示声明
          </p>
          <p className="mt-2">
            本站为 FastTunnel 开源项目的功能演示与体验站点，仅用于技术展示、学习与测试，<strong className="font-medium text-[#333]">不提供任何形式的收费服务，也不涉及支付、充值、订阅或其他经营性业务</strong>。演示环境中的账号、数据与资源可能随时重置或清理，请勿填写或上传真实敏感信息。如需正式使用，请自行部署开源版本，并自行评估所在地的合规要求。
          </p>
        </div>

        <div className="mt-8 flex flex-col items-start justify-between gap-3 border-t border-black/[0.06] pt-6 text-[12.5px] text-[#8a908c] sm:flex-row sm:items-center">
          <p>© 2019–2026 FastTunnel · Apache-2.0 License</p>
          <div className="flex flex-wrap items-center gap-x-5 gap-y-2">
            <a
              href={REPO}
              target="_blank"
              rel="noreferrer"
              className="inline-flex items-center gap-1.5 transition-colors hover:text-[#111]"
            >
              <GitHubMark className="size-3.5" />
              GitHub
            </a>
            <a
              href={GITEE_REPO}
              target="_blank"
              rel="noreferrer"
              className="inline-flex items-center gap-1.5 transition-colors hover:text-[#111]"
            >
              <GiteeMark className="size-3.5" />
              Gitee
            </a>
          </div>
        </div>
      </div>
    </footer>
  )
}

/* ---------------------------------- 页面 ---------------------------------- */

export function Home({ account, loginOpen, onLoginOpenChange }: HomeProps) {
  useBrowserTitle('FastTunnel 官网｜开源内网穿透工具_端口映射与 P2P 组网')
  const signedIn = account.phase === 'ready'
  const openLogin = () => onLoginOpenChange(true)
  // 页首（未滚动）时顶部组件透明，直接落在 Hero 的浅灰底上；滚动后才补上磨砂底与分隔线。
  // 同一份滚动位置也驱动右下角「回到顶部」按钮的显隐。
  const [scrollY, setScrollY] = useState(0)

  useEffect(() => {
    const onScroll = () => setScrollY(window.scrollY)
    onScroll()
    window.addEventListener('scroll', onScroll, { passive: true })
    return () => window.removeEventListener('scroll', onScroll)
  }, [])
  const scrolled = scrollY > 8
  const showBackToTop = scrollY > 480

  return (
    <div className="relative isolate scroll-smooth overflow-x-clip bg-[#f7f7f5] text-[#111] antialiased">
      {/* 顶部高光背景：从页面最顶端连续铺到 Hero，避免吸顶栏与 Hero 之间出现色阶接缝 */}
      <div
        aria-hidden
        className="pointer-events-none absolute inset-x-0 top-0 -z-10 h-[700px] bg-[radial-gradient(60%_60%_at_50%_0%,rgba(255,255,255,0.95),transparent)]"
      />
      <div
        className={cn(
          'sticky top-0 z-40 transition-[background-color,border-color,box-shadow] duration-200',
          scrolled
            ? 'border-b border-black/[0.06] bg-white/85 shadow-[0_12px_32px_-26px_rgba(14,28,20,0.4)] backdrop-blur-xl'
            : 'border-b border-transparent bg-transparent',
        )}
      >
        <Header account={account} onLogin={openLogin} />
      </div>

      <main>
        {/* Hero */}
        <section className="relative overflow-hidden pb-24 pt-14 sm:pt-16 md:pb-32 md:pt-24">
          <div
            aria-hidden
            className="pointer-events-none absolute -left-24 top-40 size-[320px] rounded-full bg-[#3ed87d]/20 blur-[110px]"
          />
          <div
            aria-hidden
            className="pointer-events-none absolute -right-24 top-24 size-[320px] rounded-full bg-[#3ed87d]/15 blur-[110px]"
          />

          <div className="relative mx-auto max-w-[1240px] px-5 text-center sm:px-6">
            <span className="inline-flex items-center gap-2 rounded-full border border-black/[0.07] bg-white/80 py-1.5 pl-1.5 pr-3.5 text-[12.5px] text-[#4b514d] shadow-[0_10px_30px_-18px_rgba(14,28,20,0.35)] backdrop-blur">
              <span className="inline-flex items-center gap-1 rounded-full bg-[#eafaf0] px-2 py-0.5 text-[11px] font-semibold text-[#0f8a4c]">
                <Sparkles className="size-3" />
                3.x 全新控制台
              </span>
              开源 · 可自托管 · 跨平台
            </span>

            <h1 className="mx-auto mt-6 max-w-[1000px] text-[38px] font-black leading-[1.16] tracking-[-0.035em] text-[#111] sm:text-[54px] md:text-[66px]">
              内网穿透 · P2P 组网
              <br />
              就用{' '}
              <span className="relative inline-block text-[#1fc865]">
                FastTunnel
                <svg
                  aria-hidden="true"
                  viewBox="0 0 228 14"
                  preserveAspectRatio="none"
                  fill="none"
                  className="absolute -bottom-1.5 left-0 h-3 w-full sm:-bottom-2.5 sm:h-3.5"
                >
                  <path d="M4 9.5C46 3.5 122 2 224 6.5" stroke="#3ed87d" strokeWidth="5" strokeLinecap="round" />
                </svg>
              </span>
            </h1>

            <p className="mx-auto mt-7 max-w-[660px] text-[15px] leading-7 text-[#5c625e] sm:text-[16.5px]">
              网站、SSH、远程桌面或任意 TCP / UDP 服务，一条命令发布到公网；同账号设备还能 P2P 直连、L3 组网，开源可自托管。
            </p>

            <div className="mt-8 flex flex-wrap items-center justify-center gap-3">
              {signedIn ? (
                <>
                  <Link
                    to="/console"
                    className="inline-flex h-12 items-center gap-1.5 rounded-full bg-[#111] px-7 text-[15px] font-medium text-white shadow-[0_16px_36px_-18px_rgba(17,17,17,0.7)] transition-colors hover:bg-black"
                  >
                    进入控制台
                    <ArrowUpRight className="size-4" />
                  </Link>
                  <a
                    href="#quickstart"
                    className="inline-flex h-12 items-center gap-2 rounded-full border border-black/[0.14] bg-white px-7 text-[15px] font-medium text-[#111] transition-colors hover:bg-black/[0.04]"
                  >
                    查看快速上手
                    <ArrowDownIcon />
                  </a>
                </>
              ) : (
                <>
                  <button
                    type="button"
                    onClick={openLogin}
                    className="inline-flex h-12 items-center gap-1.5 rounded-full bg-[#111] px-7 text-[15px] font-medium text-white shadow-[0_16px_36px_-18px_rgba(17,17,17,0.7)] transition-colors hover:bg-black"
                  >
                    登录控制台
                    <ArrowRight className="size-4" />
                  </button>
                  <Link
                    to="/register"
                    className="inline-flex h-12 items-center gap-1.5 rounded-full border border-black/[0.14] bg-white px-7 text-[15px] font-medium text-[#111] transition-colors hover:bg-black/[0.04]"
                  >
                    注册体验
                    <ArrowUpRight className="size-4 text-[#6b716d]" />
                  </Link>
                </>
              )}
            </div>

            <p className="mt-5 text-[12.5px] text-[#8a908c]">
              Apache-2.0 开源 · Windows / macOS / Linux · 支持自托管节点
            </p>

            <HeroVisual />
          </div>
        </section>

        <ScenariosSection />
        <FeaturesSection />
        <MeshSection />
        <ExtrasSection />
        <QuickStartSection onLogin={openLogin} signedIn={signedIn} />
        <FaqSection />
        <CtaSection onLogin={openLogin} signedIn={signedIn} />
      </main>

      <Footer onLogin={openLogin} signedIn={signedIn} />

      {/* 右下角悬浮回到顶部按钮：滚动超过 480px 后出现 */}
      {showBackToTop && (
        <button
          type="button"
          aria-label="回到顶部"
          title="回到顶部"
          onClick={() => window.scrollTo({ top: 0, behavior: 'smooth' })}
          className="fixed bottom-6 right-6 z-40 grid size-11 place-items-center rounded-full border border-black/[0.08] bg-white/90 text-[#111] shadow-[0_16px_40px_-18px_rgba(14,28,20,0.45)] backdrop-blur transition-colors hover:bg-[#111] hover:text-white sm:bottom-8 sm:right-8"
        >
          <ArrowUp className="size-5" strokeWidth={2} />
        </button>
      )}

      <LoginDialog open={loginOpen} onOpenChange={onLoginOpenChange} account={account} />
    </div>
  )
}

function ArrowDownIcon() {
  return (
    <svg aria-hidden="true" viewBox="0 0 16 16" fill="none" className="size-4">
      <path d="M8 3v10m0 0 3.5-3.5M8 13 4.5 9.5" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  )
}
