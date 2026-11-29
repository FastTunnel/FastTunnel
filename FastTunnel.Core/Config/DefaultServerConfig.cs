// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;

namespace FastTunnel.Core.Config;

public class DefaultServerConfig : IServerConfig
{
    public string WebDomain { get; set; }

    /// <summary>
    /// 自定义域名（客户端 Webs[].WWW）黑名单。支持精确域名和以点开头的后缀两种写法，
    /// 例如 <c>"bad.example.com"</c> 与 <c>".example.com"</c>（后者含全部子域）。
    /// 命中后拒绝登记映射。为空表示不限制。
    /// </summary>
    public string[] WebDomainBlacklist { get; set; } = Array.Empty<string>();

    /// <summary>
    /// 访问来源 IP 白名单，只作用于公网访客的 HTTP 请求。支持单个 IP 与 CIDR
    /// （如 <c>"192.168.0.0/24"</c>）。为空表示不限制。
    /// 判定用的是 <c>ClientIpResolver</c> 还原出的真实访客 IP，不是可伪造的 XFF。
    /// </summary>
    public string[] WebAllowAccessIps { get; set; } = Array.Empty<string>();

    /// <summary>
    /// 可信反向代理 IP / CIDR。只有来自这些地址的连接才会采信转发类请求头；
    /// 为空表示一律以 TCP 对端 IP 为准。不要配置通配网段。
    /// </summary>
    public string[] TrustedProxyIps { get; set; } = Array.Empty<string>();

    public bool EnableForward { get; set; }
    /// <summary>启用私有 P2P 信令和 WSS 中继。要求独立的 Clients 凭据。</summary>
    public bool EnableP2P { get; set; }

    /// <summary>P2P 测试邀请与设备入网码共用的 32 字节十六进制签名密钥。不设置时两者都停用。</summary>
    public string? P2PInviteKey { get; set; }

    /// <summary>设备入网台账：一次性入网码兑换出的长期凭据。</summary>
    public P2PEnrollmentOptions P2PEnrollment { get; set; } = new();

    /// <summary>
    /// L3 组网（虚拟网卡 + 虚拟 IP）。默认关闭：只做 Web / TCP 穿透的部署无需开启，
    /// 关闭时服务端不分配虚拟 IP，也不提供组网目录，客户端即使配置了 <c>P2P:EnableL3</c> 也拿不到网段。
    /// </summary>
    public P2PNetworkOptions P2PNetwork { get; set; } = new();

    public class P2PNetworkOptions
    {
        /// <summary>是否为入网设备分配虚拟 IP 并下发组网目录。开启即允许客户端创建虚拟网卡。</summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// 虚拟网段（IPv4 CIDR），例如 <c>"100.64.0.0/16"</c>。建议用 100.64.0.0/10、
        /// 10.0.0.0/8 这类与自己内网不重叠的私有段；网络地址和广播地址不参与分配。
        /// </summary>
        public string Cidr { get; set; } = "100.64.0.0/16";

        /// <summary>组网目录的缓存秒数，客户端按此周期刷新成员表。取值 10–3600。</summary>
        public int DirectorySeconds { get; set; } = 60;
    }

    public class P2PEnrollmentOptions
    {
        /// <summary>
        /// 入网台账文件（相对进程工作目录）。留空则只存内存，
        /// 进程重启后已入网设备的凭据全部失效，生产环境不建议留空。
        /// </summary>
        public string StateFile { get; set; } = "config/peers.json";

        /// <summary>可入网设备数上限，达到上限后拒绝兑换新码。</summary>
        public int MaxPeers { get; set; } = 512;

        /// <summary>入网码默认有效分钟数，取值 1–60。</summary>
        public int EnrollMinutes { get; set; } = 15;
    }

    /// <summary>公共隧道监听端口，也是默认的 P2P UDP 地址发现端口。</summary>
    public int BinPort { get; set; } = 1270;

    /// <summary>P2P 地址发现使用的 UDP 端口。省略时使用 BinPort，0 表示关闭。</summary>
    public int? P2PDiscoveryPort { get; set; }

    /// <summary>
    /// TCP/UDP 转发的服务端端口白名单。条目 <c>{ Single }</c> 放行单端口，
    /// <c>{ Start, End }</c> 放行闭区间。为空表示不限制；配置了条目时，
    /// 白名单外的端口一律拒绝登记。与域名黑名单配对使用：HTTP 靠域名收口，TCP/UDP 靠端口收口。
    /// </summary>
    public List<AllowPortOptions> AllowPorts { get; set; } = new();

    /// <summary>
    /// 单个客户端最多可占用的转发端口数（按去重后的 RemotePort 计）。0 表示不限制。
    /// 超出后新增的端口登记会被拒绝，不影响已建立的转发。
    /// </summary>
    public int MaxPortsPerClient { get; set; }

    /// <summary>
    /// 是否启用多路复用。开启后，客户端会额外建立一条长连接，所有 HTTP / TCP 转发
    /// 都在该连接上开流，不再为每条公网连接新建一条 TCP。默认开启。
    /// </summary>
    public bool EnableMux { get; set; } = true;

    /// <summary>
    /// 客户端通道的 TLS 配置。公网 HTTP 访问不受影响（同一端口按首字节分流）。
    /// </summary>
    public TlsOptions Tls { get; set; } = new();

    public class TlsOptions
    {
        /// <summary>
        /// 是否允许客户端用 TLS 连接本服务端。默认开启。
        /// 关闭后客户端只能用 Protocol=ws 明文接入。
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// 证书文件（pfx/pem）。留空则使用 <see cref="AutoGenerate"/> 自动生成的自签证书。
        /// </summary>
        public string CertFile { get; set; }

        public string CertPassword { get; set; }

        /// <summary>
        /// 未配置证书时自动生成自签证书，并持久化到 config/ft-server.pfx。
        /// 默认开启，避免自建用户被 TLS 门槛劝退。
        /// </summary>
        public bool AutoGenerate { get; set; } = true;
    }

    [Obsolete("由Tokens替换")]
    public string Token { get; set; }

    /// <summary>
    /// 旧版共享凭据列表。所有客户端共用一个 token，封禁无法定位到人，
    /// 建议改用 <see cref="Clients"/> 的一户一 token；保留仅为了兼容既有部署。
    /// </summary>
    public List<string> Tokens { get; set; }

    /// <summary>一户一 token：每个主体一条独立凭据、一个稳定 Id。</summary>
    public List<ClientCredentialOptions> Clients { get; set; } = new();

    /// <summary>
    /// 是否强制同一主体只允许一个在线会话。开启后新登录会顶掉旧会话，
    /// 防止一条凭据被多处同时使用。旧版共享 Tokens 不参与此判定。
    /// </summary>
    public bool EnforceSingleSession { get; set; } = true;

    /// <summary>带宽限速规则（字节/秒）。</summary>
    public BandwidthOptions Bandwidth { get; set; } = new();

    /// <summary>运维端点（/healthz、/metrics）行为。</summary>
    public OpsOptions Ops { get; set; } = new();

    /// <summary>负载均衡组：被动摘除阈值与恢复窗口。</summary>
    public LoadBalancerOptions LoadBalancer { get; set; } = new();

    /// <summary>访问阻断：封禁状态持久化与审计留痕。</summary>
    public AbuseOptions Abuse { get; set; } = new();

    public class AbuseOptions
    {
        public BanOptions Ban { get; set; } = new();

        public AuditOptions Audit { get; set; } = new();
    }

    public class BanOptions
    {
        /// <summary>
        /// 封禁状态文件（相对进程工作目录）。留空则只在内存里生效，
        /// 进程重启后封禁会失效，生产环境不建议留空。
        /// </summary>
        public string StateFile { get; set; } = "config/bans.json";
    }

    public class AuditOptions
    {
        /// <summary>JSONL 审计文件。留空则只保留内存缓冲。留存 ≥ 6 个月由部署层日志归档保证。</summary>
        public string FilePath { get; set; } = "config/audit.jsonl";

        /// <summary>内存检索窗口大小，超出后只保留最近的记录（文件里仍有完整历史）。</summary>
        public int MemoryCapacity { get; set; } = 10000;
    }

    public ApiOptions Api { get; set; }

    public class ApiOptions
    {
        public JWTOptions JWT { get; set; }

        public Account[] Accounts { get; set; }
    }

    public class JWTOptions
    {
        // 部署清单只往 Secret 里写 IssuerSigningKey，其余键缺省。这里必须自带可用值，
        // 否则 Expires 取 0，签出的令牌过期时间等于签发时间，登录能过、接口全回 invalid_token。
        public int ClockSkew { get; set; } = 10;

        public string ValidAudience { get; set; }

        public string ValidIssuer { get; set; }

        public string IssuerSigningKey { get; set; }

        public int Expires { get; set; } = 120;
    }

    public class Account
    {
        public string Name { get; set; }

        public string Password { get; set; }
    }
}
