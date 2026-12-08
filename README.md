<div align="center">
  
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/logo-dark.svg">
  <img src="images/logo.svg" width="150" alt="FastTunnel">
</picture>

## FastTunnel
[![License](https://img.shields.io/badge/license-Apache%202-green.svg)](https://www.apache.org/licenses/LICENSE-2.0)
[![Build](https://github.com/FastTunnel/FastTunnel/actions/workflows/ci.yml/badge.svg?branch=v3)](https://github.com/FastTunnel/FastTunnel/actions/workflows/ci.yml)
[![Nuget](https://img.shields.io/nuget/v/FastTunnel.Core)](https://www.nuget.org/packages/FastTunnel.Core/)
[![Nuget](https://img.shields.io/nuget/dt/FastTunnel.Core)](https://www.nuget.org/packages/FastTunnel.Core/)

[README](README.md) | [中文介绍](README_zh.md)  

</div>

<div align="center">

# More open source projects

## Since I couldn't afford Navicat, I built my own Navicat. [Daro - Navicat replacement](https://github.com/SpringHgui/daro)

</div>

## What is FastTunnel？
- FastTunnel is a high-performance cross-platform intranet penetration tool. With it, you can expose intranet services to the public network for yourself or anyone to access.
- Unlike other penetration tools, the FastTunnel project is committed to creating an easy-to-extensible and easy-to-maintain intranet penetration framework.
- You can build your own penetration application by referencing the nuget package of `FastTunnel.Core`, and target the business extension functions you need.

## Docs
[https://docs.suidao.io](https://docs.suidao.io)  

v2 docs (archived): [Getting started](https://github.com/SpringHgui/opentask-doc/blob/master/docs/fasttunel/getting-started.md)

## Screenshots

The desktop app puts public tunnels, P2P direct connections, port sharing and the L3 private network in one place — expose an intranet service with just a few clicks.

<table>
  <tr>
    <td align="center" width="50%"><b>Public tunnel</b><br><img src="images/desktop-public-tunnel.png" width="420" alt="Public tunnel configuration"></td>
    <td align="center" width="50%"><b>L3 private network</b><br><img src="images/desktop-l3-network.png" width="420" alt="L3 private network devices"></td>
  </tr>
  <tr>
    <td align="center" width="50%"><b>Share a local port</b><br><img src="images/desktop-share-port.png" width="420" alt="Share a local port"></td>
    <td align="center" width="50%"><b>Connect to a remote service</b><br><img src="images/desktop-connect-remote.png" width="420" alt="Connect to a remote service"></td>
  </tr>
</table>

<div align="center">

### [Download & try it now](https://github.com/FastTunnel/FastTunnel/releases/latest)

</div>

## Release downloads

`FastTunnel-Desktop-v<version>-Setup-windows-x64-unsigned.msi` installs the Windows desktop app and L3 service.
`FastTunnel-Desktop-v<version>-Portable-windows-x64.zip` runs from an extracted folder.
On macOS, download `FastTunnel-Desktop-v<version>-Portable-macos-arm64.zip` for Apple silicon or
`FastTunnel-Desktop-v<version>-Portable-macos-x64.zip` for Intel, then open the extracted `FastTunnel.app`.
For self-hosting, use `FastTunnel-Server-v<version>-NativeAOT-<os>-<arch>` or
`FastTunnel-Server-v<version>-RequiresDotNet-any.tar.gz`. For a separate command-line client, use one of the `FastTunnel-CLI-v<version>-*` downloads below.
The native macOS server archives use the `macos-arm64.tar.gz` and `macos-x64.tar.gz` suffixes.

## Client shortcut

From the extracted client directory, run `.\ftc --help` in PowerShell or `./ftc --help`
on Linux and macOS. Add the directory to `PATH` to run `ftc` from anywhere.

- Windows x64 uses `FastTunnel-CLI-v<version>-NativeAOT-windows-x64.zip`, with `ftc.exe`, `ftc.ini`, and `wintun.dll` in one
  directory. Run `.\ftc.exe mesh` from an administrator PowerShell for virtual network mode.
- Linux x64 uses `FastTunnel-CLI-v<version>-NativeAOT-linux-x64.tar.gz`.
- macOS uses `FastTunnel-CLI-v<version>-NativeAOT-macos-arm64.tar.gz` on Apple silicon and
  `FastTunnel-CLI-v<version>-NativeAOT-macos-x64.tar.gz` on Intel.

For persistent tunnels, edit the included [`ftc.ini`](FastTunnel.Client/ftc.ini) and run
`ftc start` from its directory. Existing `appsettings.ini` and `appsettings.json` files still
work. Values in `ftc.ini` override matching keys, and `ftc.<Environment>.ini` takes precedence
over `ftc.ini`.

## Performance vs frp 0.72.0

Same host, loopback, 1 KB static page, 256 keep-alive connections, TLS and logging off:

| Metric | FastTunnel | frp `type=tcp` |
|---|---|---|
| Peak throughput | **≈ 43,000 RPS** | ≈ 34,000 RPS |
| Memory (server + client) | 172–217 MB | 230–248 MB |

FastTunnel and frp `type=tcp` both sustain 10,000 RPS with zero errors; frp `type=http` saturates well
below that. The table is one local run (16-core); the charts below are the latest CI run on a shared
4-vCPU runner — compare trends rather than absolute values.

**HTTP mode** — FastTunnel Web (vhost) vs frp `type=http`:

![FastTunnel vs frp — HTTP mode](https://raw.githubusercontent.com/FastTunnel/fasttunnel-bench/main/results/latest/chart-http.png)

**TCP mode** — FastTunnel Forwards vs frp `type=tcp`:

![FastTunnel vs frp — TCP mode](https://raw.githubusercontent.com/FastTunnel/fasttunnel-bench/main/results/latest/chart-tcp.png)

Method, raw data and reproducible scripts: [FastTunnel/fasttunnel-bench](https://github.com/FastTunnel/fasttunnel-bench).

***If you use the intranet to penetrate and expose port 3389, you must pay attention to the fact that the password of the computer must be set to be more complicated to avoid being hacked by hackers to crack the computer login password and cause losses.***

***If you use the intranet to penetrate and expose port 3389, you must pay attention to the fact that the password of the computer must be set to be more complicated to avoid being hacked by hackers to crack the computer login password and cause losses.***

***If you use the intranet to penetrate and expose port 3389, you must pay attention to the fact that the password of the computer must be set to be more complicated to avoid being hacked by hackers to crack the computer login password and cause losses.***

## Repositories

[GitHub](https://github.com/FastTunnel/FastTunnel)  
[Gitee](https://gitee.com/Hgui/FastTunnel)

**If helpful, click on ⭐Star to support this project, please submit an issue if you have needs and bugs, and welcome coder to PR**

## GVP Projrct

![img1](images/gvp.png)
***

## What can FastTunnel do?
- [x] Reach intranet machines (Windows / Linux / macOS) from anywhere
- [x] Expose intranet web services via subdomains or custom domains (WeChat development, public previews)
- [x] TCP / UDP port forwarding for any intranet service (MySQL, Redis, RDP, ...)
- [x] Bind multiple domains to one client
- [x] Proxy-group load balancing: clients registering the same group name + group key + same
      domain are aggregated automatically and requests are randomly dispatched to a surviving
      member (`WebConfig.Group` / `GroupKey`, mirroring frp's `loadBalancer.group`); passive
      member removal (`FastTunnel:LoadBalancer:FailureThreshold` / `RecoverySeconds`) provides failover
- [x] Custom domain validation: rejects malformed hosts, platform-subdomain squatting and hijacking another client's mapping
- [x] Server-side custom domain blacklist (`FastTunnel:WebDomainBlacklist`)
- [x] TCP/UDP port allowlist (`FastTunnel:AllowPorts`, single port or range) and per-client port
      cap (`FastTunnel:MaxPortsPerClient`); ports outside the allowlist are rejected at registration
- [x] Single-port multiplexing (MUX): all forwards share one long-lived connection instead of reconnecting per request
- [x] TLS for the client channel (on by default) with SHA-256 certificate fingerprint pinning
- [x] Control-channel heartbeat / stale-connection detection; structured protocol stays compatible with older clients
- [x] MUX data plane over TCP or WebSocket (traverses HTTP(S)-only firewalls)
- [x] Dual-stack IPv4 / IPv6 for listeners, port forwards and intranet targets
- [x] Client authentication (Token); the matched credential is bound to the session for auditing / bans
- [x] Visitor IP allowlist (`FastTunnel:WebAllowAccessIps`, IP or CIDR)
- [x] Real client IP recovery: forwarding headers trusted only from `FastTunnel:TrustedProxyIps`
- [x] Access blocking: banned hosts/tokens/accounts get `451`, mappings are revoked, sessions disconnected, audit written
- [x] Blocking API (`api/Abuse/*`): ban / unban / record list / audit query; `permanent` level never auto-expires
- [x] One token per account (`FastTunnel:Clients`): stable subject, domain authorization, single-session enforcement, account-level bans
- [x] Ops endpoints: `/healthz`, `/metrics` (Prometheus text), `api/Ops/Traffic` per-proxy JSON
- [x] Per-proxy traffic accounting and token-bucket rate limiting (`FastTunnel:Bandwidth`), all four data paths covered
- [x] Multi-format config files: the server loads `appsettings.json` / `appsettings.ini`
      under `config/`, the client the same variants in its app directory; later files override
      earlier ones, all hot-reloadable (sample: `FastTunnel.Server/config/appsettings.sample.ini`;
      INI has no native arrays — use indexed sections for lists)
- [x] Private TCP P2P with managed UDP direct connections and WSS relay fallback; `p2p-enroll` codes let a
      device join with one command; enrolled devices are **isolated by default** — the admin grants a pair
      once on the server (`p2p-allow`) and neither client needs any P2P config or restart; a visitor-side
      SOCKS5 exit reaches any authorized port via
      `service.provider.ft:port`; `P2P:EnableL3` turns the group into a real virtual network (TUN + virtual IP +
      `.ft` names) for any protocol ([setup](README_zh.md#私有-tcp-p2p))
- [x] Built-in admin dashboard served by the server itself at `http://<node>:<BinPort>/ui/` — devices,
      enrollment codes, P2P grants, tunnel mappings, traffic, device blocking and the audit log, all backed by
      the same JWT API and ledger file as the CLI; no extra port, reverse proxy or restart needed. The
      React + TypeScript + Vite sources live in `dashboard/` and are compiled into the release archives and
      the Docker image ([details](README_zh.md#管理台上面这些命令都能点着做))
- [x] Metrics via `/metrics`, health via `/healthz`

> Two different "whitelists": the "domain name whitelist" claimed by older docs was never
> implemented — `WebAllowAccessIps` had no reader and was removed in v3.3.0. It is now
> **wired up for real** as a visitor IP allowlist. `WebDomainBlacklist` instead refuses
> registration of certain custom domains.
>
> When running behind a reverse proxy, always set `TrustedProxyIps` to your own proxy's
> source IP / CIDR. Without it, forwarding headers are ignored and the TCP peer IP is used;
> setting `0.0.0.0/0` would let visitors forge their own IP.

> See [FastTunnel.Core/README.md](FastTunnel.Core/README.md) for one-token-per-account
> (`FastTunnel:Clients`), rate limiting (`FastTunnel:Bandwidth`) and `/healthz`, `/metrics`.
 
## Contributors
<a href = "https://github.com/FastTunnel/FastTunnel/graphs/contributors">
  <img src = "https://contrib.rocks/image?repo=FastTunnel/FastTunnel"/>
</a>
 
## Join QQ Group

Group1: 798672272  
Group2: 935214348  
Group3: 768089177  

## License
Apache License 2.0
