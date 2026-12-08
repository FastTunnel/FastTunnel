<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/logo-dark.svg">
  <img src="images/logo.svg" width="150" alt="FastTunnel">
</picture>

## FastTunnel-内网穿透

[![License](https://img.shields.io/badge/license-Apache%202-green.svg)](https://www.apache.org/licenses/LICENSE-2.0)
[![Build](https://github.com/FastTunnel/FastTunnel/actions/workflows/ci.yml/badge.svg?branch=v3)](https://github.com/FastTunnel/FastTunnel/actions/workflows/ci.yml)
[![Nuget](https://img.shields.io/nuget/v/FastTunnel.Core)](https://www.nuget.org/packages/FastTunnel.Core/)
[![Nuget](https://img.shields.io/nuget/dt/FastTunnel.Core)](https://www.nuget.org/packages/FastTunnel.Core/)

[README](README.md) | [中文文档](README_zh.md)

</div>

***

<div align="center">

# 更多开源

## 由于买不起 Navicat，我手搓了一个 Navicat [Daro - navicat 替代品](https://github.com/SpringHgui/daro)

</div>

## FastTunnel
高性能跨平台内网穿透工具，使用它可以实现将内网服务暴露到公网供自己或任何人访问。
- 与其他穿透工具不同的是，FastTunnel项目致力于打造一个易于扩展、易于维护的内网穿透框架。
- 你可以通过引用`FastTunnel.Core`的nuget包构建出自己的穿透应用，并针自己所需的业务扩展功能。

## 文档
[https://docs.suidao.io](https://docs.suidao.io)  

v2 旧版文档（存档）：[快速开始](https://github.com/SpringHgui/opentask-doc/blob/master/docs/fasttunel/getting-started.md)

## 界面预览

桌面客户端把公网隧道、P2P 直连、端口共享和 L3 私网放在同一个界面里，点几下就能把内网服务暴露出去。

<table>
  <tr>
    <td align="center" width="50%"><b>公网隧道</b><br><img src="images/desktop-public-tunnel.png" width="420" alt="公网隧道配置界面"></td>
    <td align="center" width="50%"><b>L3 私网</b><br><img src="images/desktop-l3-network.png" width="420" alt="L3 私网设备列表"></td>
  </tr>
  <tr>
    <td align="center" width="50%"><b>共享本机端口</b><br><img src="images/desktop-share-port.png" width="420" alt="共享本机端口界面"></td>
    <td align="center" width="50%"><b>连接远端服务</b><br><img src="images/desktop-connect-remote.png" width="420" alt="连接远端服务界面"></td>
  </tr>
</table>

<div align="center">

### [下载立即体验](https://github.com/FastTunnel/FastTunnel/releases/latest)

</div>

## Windows 桌面客户端

Windows 安装版 `FastTunnel-Desktop-v<version>-Setup-windows-x64-unsigned.msi` 是离线 MSI，安装时注册 L3 服务。日常以普通权限启动 FastTunnel；打开「无人登录时保持 L3 在线」后，服务会在系统启动时恢复 L3。签名、安装验收和微软商店送审见 [Windows 安装版说明](FastTunnel.WindowsInstaller/README.md)。

便携版可解压 `FastTunnel-Desktop-v<version>-Portable-windows-x64.zip` 后运行 `FastTunnel.Desktop.exe`。便携包包含 Wintun，可直接离线运行。

- 门户用户可以浏览器登录、发布 HTTP 或绑定已预留的 TCP 端口，并在同账号设备之间共享 TCP 端口或加入个人私网。
- 自托管用户可以保存节点与令牌，使用 HTTP、TCP 或 UDP 映射，也可以用 `fte1` / `fte2` 入网码接入。
- 已有 `ftc.ini` 或 JSON 配置时，可直接选择文件启动。无协调节点时，可用「P2P 手动配对」交换邀请和应答。
- Windows 上创建虚拟网卡需要管理员权限。

手动打开门户模式的客户端时，如果尚未登录或登录已失效，会自动打开浏览器。主动退出登录后，可通过「登录」重新打开浏览器。

在各台设备用同一账号登录并开启「P2P 自动发现」，即可查看在线设备和共享端口。选择远端服务后，可填写本机监听端口。留空由系统分配，连接成功后会显示本机访问地址。

每条公网隧道可单独开关。账号 P2P、L3、自托管入网和配置文件也有各自的开关。
关闭桌面窗口时，FastTunnel 会隐藏到系统托盘（macOS 在菜单栏），已开启的通道继续运行。要退出应用，请右键托盘图标并选择「退出 FastTunnel」（macOS 点击菜单栏图标打开菜单）。Linux 缺少托盘宿主时，关闭窗口会最小化到任务栏，桌面需要支持系统托盘才能使用退出菜单。
在 Windows 远程桌面会话内，FastTunnel 的最小化按钮也会将窗口隐藏到托盘，以避开可能中断远程连接的原生最小化过程。
打开「开机自启」后，登录 Windows 时会恢复已开启的通道。L3 需要管理员权限时会弹出 Windows 授权确认。
手动 P2P 配对使用本次会话的邀请和应答，重启后需要交换新的配对码。

在 Windows x64 上执行 `pwsh -File FastTunnel.Desktop/publish-win.ps1` 可生成同一发布包。

## Linux 和 macOS 桌面客户端

- Linux x64 下载 `FastTunnel-Desktop-v<version>-Portable-linux-x64.tar.gz`，解压后运行 `FastTunnel/FastTunnel.Desktop`。L3 需要 `/dev/net/tun`、`iproute2` 和有认证代理的 polkit 桌面会话。
- macOS 的 Apple 芯片版为 `FastTunnel-Desktop-v<version>-Portable-macos-arm64.zip`，Intel 芯片版为 `FastTunnel-Desktop-v<version>-Portable-macos-x64.zip`，解压后打开 `FastTunnel.app`。两个包都使用临时签名，公开分发所需的 Developer ID 签名和 Apple 公证需要单独配置。

打开「L3 私网」或「自托管 L3」后，点「授权创建虚拟网卡」。已有 INI 或 JSON 配置时，可从「运行配置文件」处授权配置中的 L3。
管理员权限仅用于独立 L3 进程。关闭开关或退出桌面时会停止组网。macOS 通过成员虚拟 IP 访问，系统 `.ft` 域名解析暂未接入。

## 自托管下载

服务端使用 `FastTunnel-Server-v<version>-NativeAOT-<系统>-<架构>`，命令行客户端单独下载 `FastTunnel-CLI-v<version>-*`。
macOS 服务端原生包按芯片选择 `macos-arm64.tar.gz` 或 `macos-x64.tar.gz`。
如果平台没有对应的原生包，可选 `FastTunnel-Server-v<version>-RequiresDotNet-any.tar.gz`，需要 .NET 11 ASP.NET Core Runtime。

## 客户端命令（ngrok 风格）

客户端统一使用命令 `ftc`。在解压目录中，PowerShell 用 `.\ftc --help`，
Linux 和 macOS 用 `./ftc --help`。把客户端目录加入
`PATH` 后，就可以在任意目录使用 `ftc`。

- Windows x64 用 `FastTunnel-CLI-v<version>-NativeAOT-windows-x64.zip`，解压后 `ftc.exe`、`ftc.ini` 和 `wintun.dll`
  在同一目录。虚拟网卡组网请用管理员 PowerShell 运行 `.\ftc.exe mesh`。
- Linux x64 用 `FastTunnel-CLI-v<version>-NativeAOT-linux-x64.tar.gz`。
- macOS 的 Apple 芯片版为 `FastTunnel-CLI-v<version>-NativeAOT-macos-arm64.tar.gz`，Intel 芯片版为 `FastTunnel-CLI-v<version>-NativeAOT-macos-x64.tar.gz`。

第一次先 `login` 保存接入凭据；之后每次只给本机端口即可。不带参数运行 `login` 会自动打开浏览器确认登录，确认后终端自动继续，不需要复制地址；无图形界面时退回打印地址，也可用 `FT_NO_BROWSER=1` 只打印地址。

常驻隧道默认使用 [`ftc.ini`](FastTunnel.Client/ftc.ini)。按需取消注释并填写配置，
在该文件所在目录运行 `ftc start`。已有 `appsettings.ini` 和 `appsettings.json` 仍可读取。
`ftc.ini` 覆盖旧配置的同名键，环境专用的 `ftc.<环境名>.ini` 优先于 `ftc.ini`。

```powershell
ftc login https://node.example.net:443 <接入令牌> [证书指纹]
ftc http 8080                  # 本机 8080 -> 公网域名；不给 --domain 用工作空间开发域名
ftc http 8080 --domain myapp   # 指定子域名标签（自带域名也可以）
ftc tcp 2222:22                # 公网端口 2222 -> 本机 SSH；需先在工作空间预留 TCP 地址
ftc udp 5353:53                # 同理走 UDP
ftc start                      # 按 ftc.ini 和本机凭据常驻运行
ftc config                     # 查看本机凭据状态（不显示令牌）
ftc completion bash            # 生成 shell 补全，另有 zsh
ftc version
```

交互终端里开隧道会显示 ngrok 风格的状态面板：Session Status、Account、Version、Region、Latency、
服务端回显的 Forwarding 映射、连接数与最近日志。输出被重定向（CI/服务/管道）时自动退回普通日志流。
Latency 由心跳回显计算，需服务端一起升级；旧服务端会显示 `-`，不影响隧道。

P2P 相关命令：`p2p-enroll` 粘贴入网码注册设备（码自带节点地址与指纹，无需再填），
`p2p-pair share|connect <端口> [stun:主机:端口]` 在没有服务端时手动配对。
按工作空间签发的一次性入网码入网后，直接运行客户端即可接入私网，详见
[私有 TCP P2P](#私有-tcp-p2p)。

`--domain` 只能指定当前工作空间已注册并完成验证的域名（或子域标签）。用了不属于本工作空间的域名时，
CLI 会像 ngrok 一样立刻失败退出，并打印错误码 `ERR_FASTTUNNEL_3101`、出错域名和修复步骤；
公网访客遇到隧道未运行时会看到带 `ERR_FASTTUNNEL_3200` 的离线页；客户端在线但本机映射端口没有服务监听时，
访客会看到带 `ERR_FASTTUNNEL_3201` 的 502 页面，客户端日志也会打印同一错误码与目标地址。错误码文档见
[errors](https://docs.suidao.io/errors/err_fasttunnel_3101)。

与 ngrok 的差异：当前固定 TCP/UDP 端口需要在工作空间预留后再映射到本机端口，
命令里写的是 `公网端口:本机端口`，暂不支持只给本机端口由服务端随机分配。
客户端是透明 TCP 转发，不解析 HTTP，因此没有 ngrok 的本地 Web Interface 与 HTTP 请求列表；
请求排查请查服务端日志或管理台。L3 虚拟网卡由节点与客户端配置开关控制，见
[私有 TCP P2P](#私有-tcp-p2p)。

## 性能对比（frp 0.72.0）

单机 loopback、1KB 静态页、256 并发 keep-alive，两侧关闭 TLS 与日志：

| 指标 | FastTunnel | frp `type=tcp` |
|---|---|---|
| 峰值吞吐 | **≈ 43 000 RPS** | ≈ 34 000 RPS |
| 内存（Server+Client） | 172～217 MB | 230～248 MB |

FastTunnel 与 frp `type=tcp` 在 10 000 RPS 以内都零错误达成；frp 的 `type=http` 模式明显顶不到这个量级。
表中数据为一次本机（16 核）结果，下面的图是 CI 在共享 4 vCPU runner 上的最新结果，两者绝对值不可直接比较。

**HTTP 模式** — FastTunnel Web（vhost）对比 frp `type=http`：

![FastTunnel vs frp — HTTP 模式](https://raw.githubusercontent.com/FastTunnel/fasttunnel-bench/main/results/latest/chart-http.png)

**TCP 模式** — FastTunnel Forwards 对比 frp `type=tcp`：

![FastTunnel vs frp — TCP 模式](https://raw.githubusercontent.com/FastTunnel/fasttunnel-bench/main/results/latest/chart-tcp.png)

测试方法、原始数据与复现脚本见 [FastTunnel/fasttunnel-bench](https://github.com/FastTunnel/fasttunnel-bench)。

**使用内网穿透暴露3389端口的，一定要注意，电脑的密码一定要设置复杂一点，避免被黑客破解计算机登录密码，造成损失。**   
**使用内网穿透暴露3389端口的，一定要注意，电脑的密码一定要设置复杂一点，避免被黑客破解计算机登录密码，造成损失。**   
**使用内网穿透暴露3389端口的，一定要注意，电脑的密码一定要设置复杂一点，避免被黑客破解计算机登录密码，造成损失。**   

## 开源仓库地址
[GitHub](https://github.com/FastTunnel/FastTunnel)  
[Gitee](https://gitee.com/Hgui/FastTunnel)

**有帮助的朋友点下右上角项目的⭐Star支持一下本项目，本项开发进度需要社区的推动，无论是提交issue还是PR，亦或是完善文档；想加入FastTunnel组织请发邮件给我！**

## GVP最有价值开源项目

![img1](images/gvp.png)

## FastTunnel有哪些特性
- [x] 在任何地方远程内网计算机（Windows / Linux / macOS）
- [x] 通过子域名或自定义域名访问内网 Web 服务（常用于微信开发、对外预览）
- [x] 端口转发 / 端口映射，访问内网任意 TCP / UDP 服务（MySQL、Redis、RDP 等）
- [x] 一个客户端可绑定多个域名访问内网服务
- [x] 代理组负载均衡：多个客户端用相同组名 + 组口令 + 相同域名注册后自动成组，
      服务端按请求随机分发给组内存活成员（`WebConfig.Group` / `GroupKey`，
      对齐 frp `loadBalancer.group` 语义）；配合被动摘除
      （`FastTunnel:LoadBalancer:FailureThreshold` / `RecoverySeconds`）实现故障转移
- [x] 自定义域名校验：拒绝非法域名、平台子域抢注和覆盖他人映射
- [x] 服务端自定义域名黑名单（`FastTunnel:WebDomainBlacklist`）
- [x] TCP/UDP 端口白名单（`FastTunnel:AllowPorts`，单端口或区间）与每客户端端口数上限
      （`FastTunnel:MaxPortsPerClient`）；白名单外端口拒绝登记
- [x] 单端口多路复用（MUX）：转发复用一条长连接，不再逐条回连
- [x] 客户端通道 TLS 加密（默认开启），支持证书 SHA-256 指纹校验
- [x] 控制通道心跳与假死检测；结构化控制协议兼容旧版客户端
- [x] MUX 数据面支持 TCP / WebSocket 承载，可穿过只放行 HTTP(S) 的防火墙
- [x] IPv4 / IPv6 双栈：服务监听、端口转发、内网目标地址
- [x] 客户端身份校验（Token）；命中的凭据绑定到会话，便于审计与封禁定位主体
- [x] 访问来源 IP 白名单（`FastTunnel:WebAllowAccessIps`，支持 IP / CIDR）
- [x] 真实访客 IP 还原：仅可信代理（`FastTunnel:TrustedProxyIps`）的转发头才被采信
- [x] 访问阻断：命中封禁立即返回 451、撤销映射、断开会话并保存审计记录
- [x] 阻断接口（`api/Abuse/*`）：封禁 / 解封 / 记录列表 / 审计查询；`permanent` 级别不自动到期
- [x] 一户一 token（`FastTunnel:Clients`）：独立主体、域名授权、单会话强制；按 account 熔断不误伤他人
- [x] 运维最小集：`/healthz`、`/metrics`（Prometheus 文本）、`api/Ops/Traffic` 按代理流量明细
- [x] 按代理带宽统计与令牌桶限速（`FastTunnel:Bandwidth`），覆盖四条数据面
- [x] 多格式配置文件：服务端支持 `config/` 下的 `appsettings.json` / `appsettings.ini`，
      客户端支持程序目录下的同名变体；后加载覆盖先加载，全部支持热重载（示例见
      `FastTunnel.Server/config/appsettings.sample.ini`；INI 无原生数组，列表用节名下标）
- [ ] 内容检测（旁路送审、主动巡检）：需先完成用户协议授权，尚未实施
- [x] 私有 TCP P2P：托管 UDP 直连与 WSS 中继自动选路；`p2p-enroll` 入网码让设备免配置接入；无服务端时可 `p2p-pair` 手动配对；
      入网设备**默认隔离**，`p2p-allow` 在服务端授权一次即可，客户端不写 P2P 配置、改授权也不用重启；
      提供端可放行端口范围，访客端 SOCKS5 出口用 `服务名.提供端ID.ft:端口` 直连任意已授权端口；
      `P2P:EnableL3` 打开后是虚拟网卡组网，任意协议、任意端口按虚拟 IP 或 `成员ID.ft` 直达
- [x] 内置 Web 管理台：服务端自己在 `http://<节点>:<BinPort>/ui/` 托管，设备台账、入网码、P2P 授权、
      隧道映射、流量、审计日志一页页点着做，与 CLI 共用同一份台账和同一套 JWT 接口，
      不需要额外端口或反向代理；前端源码在 `dashboard/`，已并入发布包与镜像（详见
      [管理台](#管理台上面这些命令都能点着做)）
- [x] 指标 `/metrics`、健康检查 `/healthz`（与客户端通道同端口，按首字节分流）

> 两个「白名单」别混淆：旧文档打勾的「域名白名单限制」从未实现，那个
> `WebAllowAccessIps` 没有任何读取点，v3.3.0 曾删除；**现已重新接线**，成为真正生效的
> 访问来源 IP 白名单。`WebDomainBlacklist` 则是拒绝登记某些自定义域名，作用完全不同。
>
> 使用反向代理时务必同步配置 `TrustedProxyIps`，只填自己的代理回源 IP / CIDR：不配则
> 转发头一律不采信（按 TCP 对端 IP 判定），配成 `0.0.0.0/0` 等于把白名单交给访客自己填。

> 一户一 token（`FastTunnel:Clients`）、带宽限速（`FastTunnel:Bandwidth`）与
> `/healthz`、`/metrics` 的配置说明见 [FastTunnel.Core/README_zh.md](FastTunnel.Core/README_zh.md)。

## 私有 TCP P2P

### 设备入网：服务端维护一次，客户端装到哪都能用

不想给每台设备分发客户端配置，就让管理员在节点上签一枚一次性入网码，
设备自己兑换属于自己的长期凭据。入网后的主体与 `Clients` 里手写的条目完全等价。

节点侧开启 `FastTunnel:EnableP2P` 与 `FastTunnel:P2PInviteKey`（`p2p-invite-key` 可生成），
在**服务端工作目录**运行：

```powershell
.\FastTunnel.Server.exe p2p-enroll laptop 30
```

命令打印入网码——**节点地址与证书指纹已经签在码里（`fte2.` 自包含格式）**，设备端不需要再填任何东西。
地址取节点本机网卡、端口用配置的 `BinPort`；节点在 NAT 或反向代理之后时，建议改在管理台「入网码」页签发
（那里签出的码带的是你浏览器访问管理台用的公网地址）。设备侧把码交给客户端即可：

```powershell
.\FastTunnel.Client.exe p2p-enroll fte2.xxxx.xxxx.xxxx.xxxx.xxxx
```

也可以不带参数运行 `FastTunnel.Client p2p-enroll`，把管理员发来的码粘贴后回车。
老格式入网码（`fte1.` 开头，不带地址）仍然支持，但需要补地址与指纹：
`p2p-enroll https://node.example.net:443 <入网码> [证书指纹]`。

成功后客户端工作目录出现 `fasttunnel-peer.json`（权限 `0600`），此后直接启动
`FastTunnel.Client` 即可接入，换网络、换机器都不用再改配置。客户端配置文件中显式填写的
`FastTunnel:Token` 优先于入网凭据。入网码默认有效 15 分钟
（`FastTunnel:P2PEnrollment:EnrollMinutes`，最长 60），**只能用一次**，泄露了也已被兑换。

服务端在 `FastTunnel:P2PEnrollment:StateFile`（默认 `config/peers.json`）记录设备台账，
只保存凭据的 SHA-256 指纹，明文 token 全链路只在兑换响应里出现一次。管理接口：

| 接口 | 鉴权 | 作用 |
| --- | --- | --- |
| `POST /api/Peers/Create` | JWT | 签加入网码 |
| `POST /api/Peers/Enroll` | 入网码 | 设备兑换凭据 |
| `GET /api/Peers/List` | JWT | 列出设备、最后上线时间 |
| `POST /api/Peers/Revoke` / `Restore` | JWT | 吊销 / 恢复，吊销后进行中的会话在下一次复检即断开 |
| `POST /api/Peers/Remove` | JWT | 删除记录，需重新入网 |

设备数上限由 `FastTunnel:P2PEnrollment:MaxPeers` 控制（默认 512）。台账是单进程状态文件，
多实例部署需要共享存储，生产环境按**一副本 + 持久卷**挂载 `config/` 运行。

### 默认隔离：谁能连谁只在服务端维护一次

入网设备之间默认**互不相通**：没有在台账里授权过的一对设备，服务端配对时直接拒绝，
L3 组网目录也不会把彼此列进成员表。管理员只需要在节点上说一句话：

```powershell
# 服务端工作目录执行；端口省略即 *（全部端口，含 L3 组网）
.\FastTunnel.Server.exe p2p-allow home laptop            # 允许 laptop 访问 home 的所有端口
.\FastTunnel.Server.exe p2p-allow nas laptop 22,3389     # 只放行 SSH 与远程桌面
.\FastTunnel.Server.exe p2p-policy laptop                # 看这台设备能连谁、谁连它
.\FastTunnel.Server.exe p2p-disallow home laptop         # 撤销：进行中的隧道约 10 秒内断开
```

同样的能力也在管理接口上：`POST /api/Peers/Allow`、`POST /api/Peers/Disallow`、
`GET /api/Peers/Grants`（均需 JWT，并写入审计日志）。

客户端不需要为授权写任何配置。两端各自带着凭据向服务端领取与本机关联的策略，
`FastTunnel.Client` 据此自动生成服务与出口：

- 别人被授权访问本机 → 本机的回环服务按授权端口段开放，越权的端口拨不通；
- 本机被授权访问别人 → 本机的 SOCKS5 出口（默认 `127.0.0.1:1080`）自动多出这个目标，
  应用把代理指过去、目标写 `提供端ID.ft:端口` 即可，不需要为本机逐条开监听端口；
- 授权变了 → 客户端在下一次复检策略时整套重建通道（手上有授权的设备 15 秒一轮，暂时
  没有任何授权的设备 60 秒一轮），**不用重启**；
- 手工写过的 `Share` / `Connect` 依旧有效，与云端授权取并集：本地 `Share` 的名单只约束
  这条本地服务自己，云端授权走的是 `提供端ID.ft` 那条独立通道，本地名单拦不住它。

`*` 与覆盖 `1-65535` 的授权才放行 L3 组网：三层通道一旦建成就能送到任意端口，
比按端口授权宽得多。要两台设备组网互通，需要**双向**都签上全段授权：

```powershell
.\FastTunnel.Server.exe p2p-allow home laptop
.\FastTunnel.Server.exe p2p-allow laptop home
```

默认隔离只接管入网设备：`FastTunnel:Clients` 里手写凭据的老客户端仍按自己配置的
`P2P:Share` 名单工作，升级服务端不会让它们连不通。

### 管理台：上面这些命令都能点着做

服务端自带一个 Web 管理台，地址与 API 同源：**`http://<节点>:<BinPort>/ui/`**，
用 `FastTunnel:Api:Accounts` 里配置的账号登录，不需要额外端口、Nginx 或反向代理。

| 页面 | 能做什么 |
| --- | --- |
| 概览 | 在线客户端、设备数、授权数与流量一屏看完 |
| 设备台账 | 启用/吊销/删除设备，就地阻断或解封某台设备的外网访问，看最近活跃与凭据指纹 |
| P2P 授权 | 等价于 `p2p-allow` / `p2p-disallow` / `p2p-policy`，含每台设备的可见性视图 |
| 入网码 | 签发一次性码（等价 `p2p-enroll`），明文码只显示一次；码自带节点地址与指纹，对方粘贴即可入网 |
| 隧道映射 | 只读展示 `WebList` / `ForwardList` 与在线状态 |
| 接入配置 | 读写服务端准入闸门（`EnableForward` / `WebDomain` / `AllowPorts` / `MaxPortsPerClient` / 域名黑名单 / 访客 IP 白名单 / 可信代理），保存即热生效 |
| 流量 | 累计计数与按通道明细，另给 `/metrics` 入口 |
| 审计日志 | 分页检索谁在什么时候动了哪台设备 |

管理台与 CLI 读写同一份台账（`config/peers.json`），改完客户端在下一次策略复检时自动生效，
不用重启任何一端。前端源码在 `dashboard/`（React + TypeScript + Vite），产物由
`FastTunnel.Server/dashboard-ui` 托管，**刻意不放 `wwwroot`**：Web SDK 会把 `wwwroot` 下的文件
登记进静态资源清单，那份清单里的 `/ui/**` 指纹路由会抢走前端深链。

「接入配置」页不动你手写的 `appsettings.json`：它只把改过的键写进
`config/appsettings.override.json`（最后加载、优先级最高），因此闸门能在客户端下一次登录时
生效而不重启进程；`EnableForward`、端口白名单、域名黑名单、访客 IP 白名单这些判定都读
`IOptionsMonitor.CurrentValue`，已在传输的连接不受影响。**回退到手写配置**就是删掉这个覆盖层文件，
删掉之后配置监听会立刻回读到原值。要临时绕过管理台，直接手工编辑覆盖层同名的键也可以。

发布包与 Docker 镜像已经内置前端构建（release 工作流的 `Build dashboard` 步骤、Dockerfile 的
`dashboard` 阶段），直接下载即可用。只想自己构建时：

```bash
cd dashboard && npm ci && npm run build   # 产物 → FastTunnel.Server/dashboard-ui
```

本地联调前端用 `npm run dev`（5173 端口，已把 `/api`、`/healthz`、`/metrics` 代理到
`http://127.0.0.1:1270`，可用 `FT_API_TARGET` 覆盖）。没有构建过前端时服务端行为与之前完全一致：
`/ui` 路由不注册，`dashboard-ui` 目录不存在也不会报错。

登录前确认服务端这两项配置（缺任何一项都进不去）：

```jsonc
"FastTunnel": {
  "Api": {
    // 必须 ≥32 字节：太短时签发 JWT 会抛 IDX10720，
    // 接口返回 200 但 body 为空，登录页只显示「请求失败」
    "JWT": { "IssuerSigningKey": "<openssl rand -hex 32 的输出>" },
    "Accounts": [ { "Name": "admin", "Password": "<自己的口令>" } ]
  }
}
```

仓库自带的 `config/appsettings.json` 里那枚 `IssuerSigningKey` 是 `CHANGE_ME_…` 占位串，
能被接受但等于公开密钥，上线前务必换成自己的随机串；`Accounts` 为空时管理台没有任何可登录账号。

### 无 FastTunnel 服务端时手动配对

两端只需启动新版客户端。以 Windows 远程桌面为例，提供端运行下面第一条命令，访客端运行第二条。
示例使用 Cloudflare 的公共 STUN，也可以填自己的 STUN 地址。

```powershell
.\FastTunnel.Client.exe p2p-pair share 3389 stun:stun.cloudflare.com:3478
.\FastTunnel.Client.exe p2p-pair connect 13389 stun:stun.cloudflare.com:3478
```

1. 提供端将命令打印的一行**邀请**通过可信聊天发送给访客。
2. 访客粘贴邀请并回车，将打印的一行**应答**发回提供端。
3. 提供端粘贴应答并回车。两端显示直连就绪后，访客连接本机 `127.0.0.1:13389`。

邀请有效期为 5 分钟，操作时两端保持客户端运行。手动模式通过 UDP 直连，打洞失败会结束，
没有配置中继。局域网内可省略 STUN 参数，仅探测本机接口地址。

### 用已有协调节点发放短期测试邀请

测试者只需运行 FastTunnel 客户端。节点管理员在服务端目录运行
`FastTunnel.Server p2p-invite-key` 生成签名密钥，将其放入服务端的
`FastTunnel:P2PInviteKey`，并开启 `FastTunnel:EnableP2P`。签名密钥仅保存在协调节点。

以 Windows 远程桌面为例，在节点上运行：

```powershell
.\FastTunnel.Server.exe p2p-invite wss://node.example.net:443 rdp 3389 13389 30
```

命令生成提供端和访客端各自的 `appsettings.json`。把文件分别交给两端，放在各自的客户端工作目录，
再启动客户端。访客在本机连接 `127.0.0.1:13389`，客户端日志会显示实际走 UDP 直连、TCP/TLS 直连或 WSS 中继。
邀请默认有效 30 分钟，可配置为 1–120 分钟，只允许这一对客户端访问指定的 P2P 服务。
协调节点使用自签证书时，在有效分钟数后附上其 SHA-256 指纹。更换签名密钥会使该节点签发的旧邀请失效。

### 手动配置

两端都运行 FastTunnel 客户端。服务端在 `FastTunnel` 下启用 `"EnableP2P": true`，
并在 `Clients` 中给提供端和访客分配独立凭据，例如主体 `home` 和 `laptop`。
两端的 `FastTunnel:Server` 使用 WSS，分别填写各自的 `FastTunnel:Token`。
使用自签证书时，填写服务端启动日志提供的 `CertificateFingerprint`。

在提供端的 `FastTunnel` 下加入一行，将本机 SSH 端口授权给 `laptop`。

```json
"P2P": { "Share": { "ssh": "22@laptop" } }
```

在访客端的 `FastTunnel` 下加入一行，将本机 `2222` 接到 `home` 的 SSH 服务。

```json
"P2P": { "Connect": { "home/ssh": 2222 } }
```

两端的地址默认是 `127.0.0.1`。向多个访客授权时，可填写 `"22@laptop,desktop"`。
需要自定义地址时，可以使用下面的 `Services` 和 `Visitors` 写法。

提供端的 `FastTunnel:P2P` 配置如下。

```json
{
  "Services": [
    { "Name": "ssh", "LocalHost": "127.0.0.1", "LocalPort": 22, "AllowVisitors": ["laptop"] }
  ]
}
```

访客端的 `FastTunnel:P2P` 配置如下。

```json
{
  "Visitors": [
    { "Provider": "home", "Service": "ssh", "ListenPort": 2222 }
  ]
}
```

访客访问本机 `127.0.0.1:2222`。提供端的 SSH 端口无需对公网开放。
服务名区分大小写，主体 ID 和服务名使用字母、数字、点、下划线或连字符。
修改 P2P 客户端配置后重启客户端。

### 一次授权一台机器：端口交给访客选

不想为内网每台服务各写一行配置，就让提供端放行一组端口，由访客在需要时指定端口。
提供端把端口位写成列表、区间或 `*`：

```json
"P2P": { "Share": { "dev": "3389,8000-8100@laptop" } }
```

访客端在目标后面加一段远端端口，本机端口与它不必相同：

```json
"P2P": { "Connect": { "home/dev/3389": 13389, "home/dev/8080": 18080 } }
```

完整的 `Services` / `Visitors` 写法对应 `Ports` 与 `RemotePort` 两个字段：

```json
{ "Services": [{ "Name": "dev", "LocalHost": "127.0.0.1", "Ports": "*", "AllowVisitors": ["laptop"] }] }
```

```json
{ "Visitors": [{ "Provider": "home", "Service": "dev", "RemotePort": 3389, "ListenPort": 13389 }] }
```

`Ports` 只放开端口，主机名仍取提供端自己的 `LocalHost`，访客无法借这条路访问提供端的
其他主机；不在放行范围内的端口由提供端直接断开该流并留一条 Warning 日志。
不写 `Ports`（或 `Connect` 不带第三段）时行为与之前完全一致：端口固定在 `LocalPort`。
旧版客户端不会带端口，因此只能连未开放 `Ports` 的服务。要真正做到「任意主机名 + 任意端口」
而不逐条登记，用下一节的 SOCKS5 出口。

UDP 直连使用 .NET 自带的网络和加密 API，无需安装额外的库。启用 P2P 后，
FastTunnel 服务端默认在与 `BinPort` 相同的 **UDP** 端口提供地址发现。
在服务端防火墙、容器或云安全组放行该 UDP 端口后，仅使用上面的两行简写也能获取公网映射候选。
如需单独的发现端口，可修改服务端的 `FastTunnel:P2PDiscoveryPort`，并在两端的
`FastTunnel:Server:P2PDiscoveryPort` 填写对应的公网 UDP 端口。服务端填 `0` 可停用监听，客户端填 `0` 可停用查询。
客户端会并行查询主节点、备用节点以及各域名的多个 IPv4/IPv6 地址。两端也可配置
`P2P:StunServers`（最多 8 个），例如
`["stun:stun.cloudflare.com:3478", "stun.l.google.com:19302"]`，以增加独立的发现路径。

可设置 `P2P:DirectUdpPort` 固定直连端口。填写 `"AutoMapPort": true` 可让客户端通过 PCP 或
NAT-PMP 向 IPv4 默认网关申请临时 UDP 映射。两者均不可用时会尝试 UPnP IGD。
发现和映射得到的地址都要通过对端探测才能用于直连。

若任一端的 TCP 端口可从对端访问，可在该端的 `P2P` 下设置 `"DirectTcpPort": 7443`。
客户端会通过信令公布本机的监听地址。如果用网关转发或外部端口不同，再设置
`"DirectTcpEndpoint": "203.0.113.10:7443"`，替换为实际公网地址和端口。
两端可同时尝试 UDP 和 TCP/TLS。新连接优先使用已就绪的 UDP 直连，其次是 TCP/TLS，最后是 WSS。
`P2P:EnableUdpDirect=false` 可单独关闭 UDP 直连，`P2P:EnableDirect=false` 可强制使用中继。

应用可在 WSS 中继就绪后立即连接。日志出现「P2P UDP 直连已就绪」后，新 TCP 连接走直连，
已有连接继续使用建立时的路径。直连中断后，新连接回落到可用中继，客户端在后台重试直连。
协调连接意外中断时，仍健康的直连最多继续承载已有 TCP 流 5 秒。客户端收到撤销授权通知后立即关闭直连。
可在两端的 `P2P:AdditionalRelays` 填写备用 WSS 节点列表，字段与 `FastTunnel:Server`
相同。每个节点都启用 P2P 并配置相同的主体和 Token，客户端会并行预连这些节点。
使用反代和 443 端口时，请透传 WebSocket Upgrade，并对 `/p2p/v1` 使用 TLS 回源。
UDP 地址发现需要独立放行或转发，特别是反代已在 UDP/443 提供 HTTP/3 时。
直连通过 WSS 信令交换临时 ECDH 公钥，随后用 AES-GCM 保护 UDP 数据。
中继数据在两段 WSS 上加密，中继服务器可以接触数据。两端都升级后可使用新版直连协议，
旧客户端仍可使用 WSS 中继。

直连失败时，客户端会记录尝试次数、角色、阶段、耗时和候选计数。常见原因包括
`no_remote_candidates`（缺少对端候选）、`no_probe_response`（发送探测但未收到回应）、
`selection_timeout`（已收到对端探测流量，但候选未完成确认）、`commit_timeout`（最终确认超时）、
`tcp_connect_failed`（TCP 连接失败）和 `tcp_tls_failed`（TLS 握手或会话绑定失败）。
失败日志默认省略候选 IP、Token 和密钥。若已有可用备用候选，最终确认失败时会在同一轮快速重选。

### 主机名 + 任意端口：访客本机 SOCKS5 出口

上一节的 `Connect` 要为一个端口开一个本机监听。想让浏览器、SSH 客户端、数据库工具直接连远端的
任意端口，在**访客端**开一个 SOCKS5 出口：

```json
{
  "FastTunnel": {
    "Server": { "Protocol": "wss", "ServerAddr": "p2p.example.com", "ServerPort": 8443, "CertificateFingerprint": "..." },
    "Token": "visitor-token",
    "P2P": {
      "Socks5": 1080,
      "Socks5Via": [ "home/dev", "work/file" ]
    }
  }
}
```

把应用（或浏览器）的 SOCKS5 代理指向 `127.0.0.1:1080`，目标地址写成
**`服务名.提供端ID.ft`**，端口由应用自己决定——访问提供端 RDP 就是 `dev.home.ft:3389`，
SSH 就是 `dev.home.ft:22`，无需再为每个端口登记监听。只写 `提供端ID.ft` 时，要求该提供端在该
出口里只有一个服务。

* `Socks5` 是本机监听端口（`0` 表示不启用），只会绑定 `127.0.0.1` 与 `::1`，不对外提供服务。
* `Socks5Via` 留空时复用 `Connect`/`Visitors` 里已登记的全部通道；写出来则只放行列出的
  `提供端ID/服务名`（最多 16 个），SOCKS 出口不需要为本机端口占位。
* 支持版本 5、`CONNECT` 命令、域名/IPv4/IPv6 目标；不提供鉴权（只监听回环），不支持 UDP 转发。
* 端口能否连由**提供端**的 `Ports` 决定：`"*@guest"` 或 `"3389,8000-8100@guest"` 才能配合 SOCKS
  选端口；只提供固定 `LocalPort` 的服务，走 SOCKS 也只会连那个端口。主机名一律取提供端自己的
  `LocalHost`，出口不会变成访问提供端内网的跳板。
* 目标名无法解析、端口不在放行范围、隧道尚未就绪时，SOCKS 返回标准错误码（0x02 连接不被允许、
  0x04 目标不可达），应用会看到普通的连接被拒。

至此一条授权覆盖一台机器的任意端口，体验上接近「同一个网段」，但仍不是虚拟网卡：只有走这个 SOCKS
代理的流量在隧道里，本机路由表和其他应用不受影响。

### L3 组网：虚拟网卡、虚拟 IP 与 `.ft` 域名

要让远端设备像局域网里一样按 IP 直达——ping、scp、smb、任何不认代理的应用——打开 L3：
服务端分配虚拟 IP 并下发组网目录，两端各建一块虚拟网卡，TCP/UDP 状态仍由两端内核负责。

**服务端**（配一次，全体入网设备共用）：

```json
{
  "FastTunnel": {
    "P2PNetwork": { "Enabled": true, "Cidr": "100.64.0.0/16", "DirectorySeconds": 60 }
  }
}
```

`Enabled` 默认 `false`：未开启时组网目录接口直接 404，服务端不分配任何地址，客户端即使配了
`EnableL3` 也只是按刻钟重试。网段建议用 `100.64.0.0/10` 这类与自己内网不重叠的私有段，
网络地址和广播地址不参与分配；地址记在入网台账里，撤销设备即回收。

**客户端**（每台要进组的设备，凭据仍是入网码换来的 token）：

```json
{
  "FastTunnel": {
    "Server": { "Protocol": "wss", "ServerAddr": "p2p.example.com", "ServerPort": 8443, "CertificateFingerprint": "..." },
    "Token": "enroll-token",
    "P2P": { "EnableL3": true }
  }
}
```

`EnableL3` 默认 `false`——只做 Web / TCP 穿透的部署不用开，关闭时不建网卡、不需要管理员权限，
其余 P2P 功能不受影响。打开后可调：

| 配置 | 默认 | 说明 |
| --- | --- | --- |
| `L3Interface` | Linux `ft0`、Windows `FastTunnel` | 网卡名，只允许字母、数字和 `- _ .`，最长 15 字符。macOS 由系统分配 `utunN` |
| `L3Mtu` | `1400` | 给直连封装留出首部余量；超出 576–1500 会被收敛到边界 |
| `L3Dns` | `true` | 占住本端虚拟地址的 53 端口应答 `.ft`，其余域名转给系统 DNS |

之后组网内互相按虚拟 IP 直达，任意端口都是真连接：

```bash
ping 100.64.0.2
ssh root@100.64.0.2
smbclient //100.64.0.2/视频
```

* 每对成员只由编号较小的一侧开流；两侧同时主动连接时，后到的一条会被当作重复通道丢弃。
* 通道没就绪时直接丢包，让内核重传，不为掉线设备积压；成员掉线不影响其余设备互通。
* Windows 同账号 L3 私网默认放行当前成员的入站流量。规则按虚拟网卡、本机虚拟 IP 和成员虚拟 IP 匹配，目录变化时更新，停止组网时删除。自托管组网的自动规则放行组网网段的 ICMPv4 回显请求。
* 桌面端「L3 私网」可给设备添加本机备注，例如「公司电脑」。备注保存在当前电脑，设备的 `.ft` 地址和虚拟 IP 继续显示在列表里。
* UDP 打洞一次没通不算数：同一个信令会话里最多重打 3 轮（首轮等满 12 秒，后两轮各 6 秒，此时两边的候选地址已经交换过），
  连续 2 个会话都没打通才请服务端改派中继保活；中继断开后会重新给直连一轮机会。已经建起来的通道不会中途换链路，
  所以徽章从「服务端中继」变成「P2P 直连」要等这条通道下一次重连。
* 桌面端成员行按本端通道实况标注链路：直连写「P2P 直连」、绕服务器的写「服务端中继」、没通道写「未连通 · 已丢弃 N」；对端进程还没上报链路类型时只写「通道就绪」，不猜直连还是中继。状态行说的是本机已就绪，不等于对端可达。
* 服务端可以重新发放地址，客户端拿到新目录后会自动重建网卡——要稳定标识请用 `.ft` 域名而不是 IP。
* 成员只能冒充自己的地址：建流时校验 SYN 声明的虚拟 IP 在目录里，之后每个包的源地址也必须与该通道成员一致。

**权限**：Linux 需要能读写 `/dev/net/tun` 并有 `CAP_NET_ADMIN`（`sudo` 运行即可）；Windows 需要
管理员权限。Windows 精简包已经将 `wintun.dll` 放在客户端同目录。缺权限或缺 DLL 时只留一条 warning，
不会拖垮其他 P2P 功能。macOS 需要以管理员权限运行 CLI。个人私网先用 `sudo -H ./ftc login`
登录，再用 `sudo -H ./ftc mesh` 启动，按 Ctrl+C 退出。自托管组网可用 `sudo ./ftc start` 读取启用 L3 的客户端配置。

**`.ft` 域名解析**：本端占住自己虚拟地址的 `:53`——目的地址是本机自己的包由内核就地投递，
不经网卡，所以这里是真的监听一个端口。查 `成员ID.ft` 直接得到它的虚拟 IP，成员名是纯 ASCII 时
也认（`diskstation.ft`）；目录外的名字回 NXDOMAIN，`AAAA` 回空答案让应用立刻改问 A。
不属于 `.ft` 的查询原样转给系统正在用的 DNS（会剔除回环、组播和本网段），因此正常上网不受影响；
上游全无或超时则保持沉默，由应用自己去问别的服务器，比给一个假答案好。

`L3Dns` 为真时还会把这块网卡的解析指过去：Windows 用 `netsh` 下发 DNS 与连接后缀（同时关掉对
内网地址的注册和 DNSSEC 校验）；Linux 用 `resolvectl dns` + `resolvectl domain ~ft` 做后缀分流，
绝不直接改 `/etc/resolv.conf`。机器上没有 systemd-resolved（部分容器和精简发行版）时这一步会失败
并留 warning——把 `100.64.0.1` 加进系统 DNS 即可用上 `.ft`，或者直接按虚拟 IP 连接。
macOS 不会自动配置系统 `.ft` 解析，请直接使用成员虚拟 IP。
不想让客户端碰系统解析配置就设 `"L3Dns": false`，组网仍按 IP 全端口互通。

### 打洞排障

手动配对的两端都会打印「本地候选 N，STUN 公网映射 M」；托管模式的直连失败日志带有同样的
候选计数。先看这一行判断卡在哪一步。

- `M` 为 0：STUN 没有返回可用地址。公共节点并非全部可达，换一个再试。实测多数网络可用的是
  Cloudflare 和 Google 的节点；查询无响应时，先确认本机 UDP 出网未被防火墙拦截。
- `M` 大于 0 仍失败：对端候选没有送达，通常是某端在对称 NAT 后或运营商未放行 UDP 入站。
  托管模式会自动回落到 WSS 中继，手动模式没有中继，需要换一个 STUN 或改用托管模式。
- 两端都有可互通的 IPv6 时，IPv6 候选不经过 NAT，通常最稳。

映射到的地址不是自己的公网出口时，是虚拟网卡接管了路由，而不是 STUN 出错。用
`curl myip.ipip.net` 取真实出口 IP，与日志里的候选对比：候选中出现 `100.64.0.0/10`、
`169.254.0.0/16`、`198.18.0.0/15`，或出口 IP 与候选完全不同，说明 VPN/TUN 在转发探测流量。
退出 VPN 后重新生成邀请。仅开启 HTTP/SOCKS 代理不影响打洞，代理不接管 UDP 默认路由。

其他容易忽略的前提：手动配对要求两端系统时间相差在 30 秒内，否则会报「已过期或两端时间不同步」；
提供端收到应答后只有约 25 秒打洞窗口，超时请重新走一遍配对；两端都要保持命令窗口开启，关闭即拆除映射。

## 感谢以下贡献者
<a href = "https://github.com/FastTunnel/FastTunnel/graphs/contributors">
  <img src = "https://contrib.rocks/image?repo=FastTunnel/FastTunnel"/>
</a>  

## QQ群交流群
加群交流FastTunnel相关的使用问题、bug、需求等  
群1：798672272  
群2：935214348  
群3：768089177  

## License
Apache License 2.0

## 特别声明

本项目已加入 [dotNET China](https://gitee.com/dotnetchina)  组织。<br/>

![dotnetchina](https://images.gitee.com/uploads/images/2021/0324/120117_2da9922c_416720.png "132645_21007ea0_974299.png")
