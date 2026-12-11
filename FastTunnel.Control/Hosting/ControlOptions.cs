// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FastTunnel.Control.Hosting;

/// <summary>
/// 控制面配置。规范第 4 节要求启动期校验提供程序、连接与迁移状态，失败时阻止启动，
/// 因此这里集中做形状校验，真正连库的校验在 <see cref="StartupGuards"/> 里。
/// </summary>
public sealed class ControlOptions
{
    public DatabaseOptions Database { get; set; } = new();
    public ConnectionStringsOptions ConnectionStrings { get; set; } = new();
    public IdentityOptionsSection Identity { get; set; } = new();
    public MailOptions Mail { get; set; } = new();
    public GatewayOptions Gateway { get; set; } = new();
    public LimitsOptions Limits { get; set; } = new();
    public NodeOptions Nodes { get; set; } = new();
    public FeatureOptions Features { get; set; } = new();
    public QuotaOptions Quotas { get; set; } = new();
    public OpsOptions Ops { get; set; } = new();

    /// <summary>入网客户端台账与在线判定。</summary>
    public DevicesOptions Devices { get; set; } = new();

    /// <summary>
    /// 单节点部署：启动时按配置落一个 Active 节点，跳过尚未交付的节点注册流程。
    /// 多节点部署保持关闭，节点仍由运营签发的引导凭据注册。
    /// </summary>
    public SingleNodeOptions SingleNode { get; set; } = new();

    /// <summary>数据面在线观测：把域名页的两个状态接到线上真实情况，缺配置即停用，不影响其它功能。</summary>
    public ObservationOptions Observation { get; set; } = new();

    /// <summary>
    /// 返回所有缺失或不合规项，一次性报全，避免部署者改一项试一次。
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();

        switch (Database.Provider)
        {
            case DatabaseProvider.Sqlite:
                if (string.IsNullOrWhiteSpace(Database.SqliteDataSource))
                {
                    problems.Add("Database:SqliteDataSource 为空。默认值 runtime/fasttunnel-control.db，需指向持久卷");
                }
                break;
            case DatabaseProvider.PostgreSql:
                if (string.IsNullOrWhiteSpace(ConnectionStrings.Control))
                {
                    problems.Add("ConnectionStrings:Control 为空。PostgreSQL 连接串必须由环境或机密配置提供，不给默认值");
                }
                break;
            default:
                problems.Add($"Database:Provider={Database.Provider} 未支持，可取 Sqlite 或 PostgreSql");
                break;
        }

        if (string.IsNullOrWhiteSpace(Identity.IssuerSigningKey) || Identity.IssuerSigningKey.Length < 32)
        {
            problems.Add("Identity:IssuerSigningKey 缺失或短于 32 字符。生成方式：dotnet run -- project bootstrap-keys，或从密钥管理服务注入");
        }
        if (string.IsNullOrWhiteSpace(Identity.Issuer))
        {
            problems.Add("Identity:Issuer 为空，令牌签发方无法校验");
        }

        if (string.IsNullOrWhiteSpace(Gateway.EdgeDomain))
        {
            problems.Add("Gateway:EdgeDomain 为空。这是公网入口的通配域名，例如 ft.example.net");
        }
        if (string.IsNullOrWhiteSpace(Gateway.AgentDomain))
        {
            problems.Add("Gateway:AgentDomain 为空。客户端回连节点用的域名必须与入口域名分开");
        }
        if (string.IsNullOrWhiteSpace(Gateway.ConsoleDomain))
        {
            problems.Add("Gateway:ConsoleDomain 为空。控制台与入口分开才能让会话 Cookie 不参与公网子域命名空间");
        }
        if (Gateway.DevelopmentDomainSuffix is null || !IsValidDnsSuffix(Gateway.DevelopmentDomainSuffix))
        {
            problems.Add("Gateway:DevelopmentDomainSuffix 需要是以点开头的 DNS 后缀，例如 .ft.example.net（开发域名 = <入口>--<工作空间> + 该后缀）");
        }
        else if (!string.IsNullOrWhiteSpace(Gateway.EdgeDomain)
            && !SuffixUnder(Gateway.DevelopmentDomainSuffix, Gateway.EdgeDomain))
        {
            // 开发域名和入口域名共用一张通配证书与同一批监听；分叉的话路由能建出来但永远没证书。
            problems.Add($"Gateway:DevelopmentDomainSuffix（{Gateway.DevelopmentDomainSuffix}）必须落在 Gateway:EdgeDomain（{Gateway.EdgeDomain}）之内，否则通配证书覆盖不到");
        }
        foreach (var suffix in Gateway.PlatformDomainSuffixes)
        {
            if (!IsValidDnsSuffix(suffix))
            {
                problems.Add($"Gateway:PlatformDomainSuffixes 含非法项「{suffix}」，每项需要以点开头且不含通配符或协议");
            }
        }
        if (Gateway.PlatformDomainSuffixes.Count == 0)
        {
            problems.Add("Gateway:PlatformDomainSuffixes 为空，无法校验预留平台域名的可申请范围");
        }

        if (Nodes.LeaseRenewSeconds is < 30 or > 3600)
        {
            problems.Add("Nodes:LeaseRenewSeconds 需在 30-3600 之间，用于租约到期回收");
        }
        if (Nodes.PolicyValiditySeconds is < 30 or > 900)
        {
            problems.Add("Nodes:PolicyValiditySeconds 需在 30-900 之间。规范建议 120 秒，决定撤销传播的最晚上线时间");
        }

        if (SingleNode.Enabled)
        {
            if (string.IsNullOrWhiteSpace(SingleNode.Name))
            {
                problems.Add("SingleNode:Name 为空。单节点需要有唯一名称");
            }
            if (string.IsNullOrWhiteSpace(SingleNode.PublicAddr))
            {
                problems.Add("SingleNode:PublicAddr 为空。单节点需要给客户端回连的公开地址");
            }
            if (string.IsNullOrWhiteSpace(SingleNode.ListenDomain))
            {
                problems.Add("SingleNode:ListenDomain 为空。固定端口的监听冲突域由它界定");
            }
            if (SingleNode.PortPoolStart is < 1 or > 65535 || SingleNode.PortPoolEnd is < 1 or > 65535
                || SingleNode.PortPoolEnd < SingleNode.PortPoolStart)
            {
                problems.Add("SingleNode:PortPoolStart/End 需在 1-65535 之间且起始不大于结束");
            }
        }

        if (Mail.Smtp is not null && !string.IsNullOrWhiteSpace(Mail.Smtp.Host) && Mail.From is null)
        {
            problems.Add("Mail:From 为空，SMTP 已配置却没有发信地址");
        }
        // 注册不走邮件验证时，Mail 整段都可以留空；未落盘的邮件只影响「忘记密码」，
        // 不值得为此挡住没有邮箱服务的部署。开启验证后才强制要求发信通道。
        if (Features.RequireEmailVerification && Mail.Smtp is null && string.IsNullOrWhiteSpace(Mail.Directory))
        {
            problems.Add("已开启 Features:RequireEmailVerification，但 Mail 既没有 Smtp 也没有 Directory。验证邮件需要一个可用发信通道");
        }

        if (Quotas.MaxDevices < 1 || Quotas.MaxEdges < 1)
        {
            problems.Add("Quotas:MaxDevices 与 Quotas:MaxEdges 至少为 1");
        }

        if (Devices.HeartbeatSeconds is < 5 or > 600)
        {
            problems.Add("Devices:HeartbeatSeconds 需在 5-600 之间，客户端按此周期回报在线，门户按 3 倍判离线");
        }

        return problems;
    }

    /// <summary>合法 DNS 后缀：以点开头、纯小写标签、不含通配符、协议或路径。</summary>
    private static bool IsValidDnsSuffix(string suffix)
    {
        if (!suffix.StartsWith('.') || suffix.Length < 3 || suffix.EndsWith('.'))
        {
            return false;
        }
        if (suffix.IndexOfAny(['*', '/', '@', ':', ' ']) >= 0)
        {
            return false;
        }
        foreach (var label in suffix[1..].Split('.'))
        {
            if (label.Length is 0 or > 63)
            {
                return false;
            }
            for (var i = 0; i < label.Length; i++)
            {
                var c = label[i];
                var ok = (c is >= 'a' and <= 'z') || (c is >= '0' and <= '9') || c is '-' or '_';
                if (!ok)
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>后缀是否落在入口域名之下：<c>.ft.example.net</c> 对 <c>ft.example.net</c> 成立；
    /// 更深的层级后缀（<c>.dev.ft.example.net</c>）同样被 <c>*.ft.example.net</c> 通配证书覆盖。</summary>
    private static bool SuffixUnder(string suffix, string edgeDomain)
    {
        var root = "." + edgeDomain.Trim().TrimStart('.').TrimEnd('.');
        return suffix.EndsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}

public enum DatabaseProvider
{
    Sqlite = 0,
    PostgreSql = 1,
}

public sealed class DatabaseOptions
{
    public DatabaseProvider Provider { get; set; } = DatabaseProvider.Sqlite;

    /// <summary>初期默认持久化 SQLite，控制面单实例部署，目录挂载持久卷。</summary>
    public string SqliteDataSource { get; set; } = "runtime/fasttunnel-control.db";

    /// <summary>
    /// 启动期是否自动应用迁移。生产升级建议走单独的迁移命令，把这一项关掉；
    /// 关掉后仍会校验迁移状态，落后即拒绝启动。
    /// </summary>
    public bool MigrateOnStartup { get; set; } = true;

    /// <summary>SQLite 单实例写锁下的忙等时间。</summary>
    public int BusyTimeoutMs { get; set; } = 5000;
}

public sealed class ConnectionStringsOptions
{
    public string? Control { get; set; }
}

public sealed class IdentityOptionsSection
{
    public string Issuer { get; set; } = "fasttunnel-control";

    /// <summary>访问令牌签名密钥。只留在部署侧的 Secret 或机密配置，绝不入库、不入日志。</summary>
    public string? IssuerSigningKey { get; set; }

    public int AccessTokenMinutes { get; set; } = 10;

    public int RefreshTokenDays { get; set; } = 30;

    /// <summary>刷新令牌轮换后旧令牌的一次性宽限，用于并发刷新请求。</summary>
    public int RefreshGraceSeconds { get; set; } = 30;

    /// <summary>设备会话凭据的有效期，客户端需要在此期间续签。</summary>
    public int DeviceSessionMinutes { get; set; } = 60;

    /// <summary>浏览器批准流程的挑战有效期。CLI 登录等待用户操作，给 5 分钟。</summary>
    public int ChallengeMinutes { get; set; } = 5;

    public int MinPasswordLength { get; set; } = 6;

    public int MaxFailedLogins { get; set; } = 8;

    public int LockoutMinutes { get; set; } = 15;

    /// <summary>控制台会话 Cookie 的域。留空表示 host-only，这是规范要求的默认形态。</summary>
    public string? CookieDomain { get; set; }
}

public sealed class MailOptions
{
    public SmtpSection? Smtp { get; set; }

    /// <summary>没有 SMTP 时把邮件写到目录，开发环境从文件里取验证链接。</summary>
    public string? Directory { get; set; }

    public string? From { get; set; }

    public string? DisplayName { get; set; }

    /// <summary>验证链接的有效期。规范建议一次性使用，这里控制的是未点击前的可用窗口。</summary>
    public int TokenLifetimeHours { get; set; } = 24;
}

public sealed class SmtpSection
{
    public required string Host { get; set; }
    public int Port { get; set; } = 587;
    public bool UseStartTls { get; set; } = true;
    public bool UseSsl { get; set; }
    public string? User { get; set; }
    public string? Password { get; set; }
}

public sealed class GatewayOptions
{
    /// <summary>公网入口域名（访客访问），形如 *.ft.example.net。</summary>
    /// <summary>公网入口域名（访客访问），形如 *.ft.example.net。</summary>
    // 不给默认值也不标 required：配置 DTO 由 binder 无参构造，缺项统一走 Validate() 报全，
    // 避免「绕过了校验的编译期默认值」和「binder 构造失败」两种噪音。
    public string? EdgeDomain { get; set; }

    /// <summary>客户端回连域名（agent.example.com）。</summary>
    public string? AgentDomain { get; set; }

    /// <summary>控制台域名（app.example.com）。</summary>
    public string? ConsoleDomain { get; set; }

    /// <summary>运营后台域名（ops.example.com），与控制台分开登录入口。</summary>
    public string? OpsDomain { get; set; }

    /// <summary>开发域名后缀，工作空间创建时幂等分配 &lt;入口&gt;--&lt;slug&gt;&lt;suffix&gt;。必须以点开头。</summary>
    public string DevelopmentDomainSuffix { get; set; } = ".ft.example.net";

    /// <summary>允许预留的平台后缀。</summary>
    public List<string> PlatformDomainSuffixes { get; set; } = [];

    /// <summary>保留名称：控制台、代理、基础设施域名以及平台词汇不能被占用。</summary>
    public List<string> ReservedNames { get; set; } = ["www", "api", "app", "ops", "mail", "admin", "root", "node", "relay", "stun", "acme"];

    /// <summary>域名释放后的隔离天数，期间同名不可再分配。</summary>
    public int DomainIsolationDays { get; set; } = 30;

    /// <summary>TCP 端口释放后的隔离天数。</summary>
    public int PortIsolationDays { get; set; } = 7;

    /// <summary>ACME 注册邮箱与根地址；留空表示只使用平台通配证书。</summary>
    public string? AcmeEmail { get; set; }

    public string? AcmeRoot { get; set; }

    /// <summary>证书到期前多少天开始续期。</summary>
    public int CertificateRenewDays { get; set; } = 21;

    /// <summary>平台通配证书的文件位置（首版），私网中继与入口共用。</summary>
    public string? WildcardCertPath { get; set; }
    public string? WildcardKeyPath { get; set; }
}

public sealed class LimitsOptions
{
    /// <summary>注册、发信、验证、登录分别限流（规范第 4 节）。窗口内请求数上限。</summary>
    public int RegisterPerHour { get; set; } = 5;
    public int RegisterPerIpPerHour { get; set; } = 10;
    public int SendVerifyPerHour { get; set; } = 6;
    public int VerifyPerHour { get; set; } = 20;
    public int LoginPerMinutePerAccount { get; set; } = 5;
    public int LoginPerMinutePerIp { get; set; } = 30;
    public int ResetPerHour { get; set; } = 5;
    public int EnrollPerTenantPerHour { get; set; } = 30;
    public int NodeBootstrapPerHour { get; set; } = 10;
    public int WritePerMinutePerAccount { get; set; } = 120;
}

public sealed class NodeOptions
{
    public int HeartbeatSeconds { get; set; } = 20;
    public int SnapshotPollSeconds { get; set; } = 15;
    public int LeaseRenewSeconds { get; set; } = 300;

    /// <summary>策略与节点授权的有效期窗口。控制面不可达时，已建立的会话只能活到这里。</summary>
    public int PolicyValiditySeconds { get; set; } = 120;

    /// <summary>撤销记录的保留窗口，超过后不再随快照下发。</summary>
    public int RevocationRetentionMinutes { get; set; } = 30;

    /// <summary>节点虚拟地址回收等待窗口。</summary>
    public int AddressRecycleMinutes { get; set; } = 60;

    /// <summary>单节点最多承接的租户数，调度时兜底。</summary>
    public int MaxTenantsPerNode { get; set; } = 5000;
}

/// <summary>
/// 入网客户端台账（C 端「客户端管理」）。控制面在配对登录兑换时按「租户 + 设备证书指纹」落一行 <c>device</c>，
/// 客户端运行期定期打心跳；门户据此显示在线/离线与历史。
/// </summary>
public sealed class DevicesOptions
{
    /// <summary>
    /// 客户端心跳周期（秒）。在线判定为「最近一次心跳距今 &lt; 3 × 本值」，给一次丢包 + 一次重连的容错窗口。
    /// 与数据面节点 <see cref="NodeOptions.HeartbeatSeconds"/> 同默认值，便于运维一个口径。
    /// </summary>
    public int HeartbeatSeconds { get; set; } = 20;
}

/// <summary>
/// 单节点端口池。配置项直接描述数据面节点，不依赖引导凭据注册；
/// 控制面用它给固定 TCP/UDP 地址预留与端点租约提供唯一承载节点。
/// </summary>
public sealed class SingleNodeOptions
{
    public bool Enabled { get; set; }

    public string Name { get; set; } = "single-node";

    public string? Region { get; set; } = "默认";

    /// <summary>客户端回连节点的公开地址，例如 agent.example.com。</summary>
    public string? PublicAddr { get; set; }

    /// <summary>单端口分流监听端口（FastTunnel 的 BinPort）。</summary>
    public int BinPort { get; set; } = 1270;

    /// <summary>固定地址端口池的监听域名，通常与 Gateway:EdgeDomain 一致。</summary>
    public string? ListenDomain { get; set; }

    public int PortPoolStart { get; set; }

    public int PortPoolEnd { get; set; }
}

public sealed class FeatureOptions
{
    /// <summary>开放注册总开关，滥用事件时可立即暂停注册。</summary>
    public bool RegistrationOpen { get; set; } = true;

    /// <summary>
    /// 是否要求新账号点验证邮件才能开通工作空间。默认关闭：当前部署没有邮箱服务，
    /// 注册即激活并建好工作空间；接入 SMTP 后可改回 true 恢复验证流程。
    /// </summary>
    public bool RequireEmailVerification { get; set; }

    public bool HttpsEnabled { get; set; } = true;
    public bool P2pEnabled { get; set; }
    public bool TcpEnabled { get; set; }
    public bool CustomDomainEnabled { get; set; }
    /// <summary>只按租户灰度：开启后仅这些工作空间能用私网。</summary>
    public List<string> P2pTenantAllowList { get; set; } = [];
    public List<string> TcpTenantAllowList { get; set; } = [];
}

public sealed class QuotaOptions
{    /// <summary>公测初始建议：每租户 2 个在线 HTTPS 入口、5 台设备。</summary>
    public int MaxDevices { get; set; } = 5;
    public int MaxEdges { get; set; } = 2;
    public int MaxTcpUdpPorts { get; set; }
    public int MaxDomains { get; set; } = 1;
    public long MaxMonthlyBytes { get; set; } = 100L * 1024 * 1024 * 1024;
    public long MaxRelayMonthlyBytes { get; set; } = 20L * 1024 * 1024 * 1024;
    public int MaxConcurrentSessions { get; set; } = 512;
    /// <summary>中继单租户并发与排队上限，防止大流量用户打满中继。</summary>
    public int MaxRelayConcurrentPeers { get; set; } = 16;
    public int MaxRelayQueueKbytes { get; set; } = 4096;
}

/// <summary>
/// 启动守卫。配置不全当场抛，并写明缺哪一项、去哪儿抄；禁止静默退回兜底值继续对外服务。
/// </summary>
public static class StartupGuards
{
    public static void EnsureConfigured(ControlOptions options)
    {
        var problems = options.Validate();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                "FastTunnel.Control 配置不完整，拒绝启动：" + Environment.NewLine +
                string.Join(Environment.NewLine, problems.Select(p => "  - " + p)));
        }
    }

    /// <summary>SQLite 走文件路径，目录不存在时给出可诊断的失败而不是让 EF 在第一次写入时才炸。</summary>
    public static void EnsureSqliteDirectory(ControlOptions options)
    {
        if (options.Database.Provider != DatabaseProvider.Sqlite)
        {
            return;
        }

        var path = ResolveSqlitePath(options.Database.SqliteDataSource);
        if (path is ":memory:" or "file::memory:" || path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    /// <summary>持久化目录：SQLite 文件、DataProtection 密钥环、开发环境的发信落盘目录都挂在这里。</summary>
    public static string StorageDirectory(ControlOptions options)
    {
        var path = ResolveSqlitePath(options.Database.SqliteDataSource);
        if (path is ":memory:" or "file::memory:" || path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "runtime"));
        }
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
        {
            directory = Path.GetFullPath("data");
            Directory.CreateDirectory(directory);
        }
        return directory;
    }

    public static string BuildConnectionString(ControlOptions options) => options.Database.Provider switch
    {
        DatabaseProvider.PostgreSql => options.ConnectionStrings.Control!,
        // Foreign Keys 必须显式打开：SQLite 默认不校验外键，含租户的复合约束会变成摆设。
        // 路径转绝对：否则同一份配置在 dotnet run（工作目录=项目目录）与 systemd/容器（工作目录=发布目录）
        // 下会各自开出一个库文件，表现为「迁移已应用但数据不见了」。
        _ => $"Data Source={ResolveSqlitePath(options.Database.SqliteDataSource)};Cache=Shared;Foreign Keys=True",
    };

    internal static string ResolveSqlitePath(string value)
    {
        const string keyword = "Data Source=";
        var index = value.IndexOf(keyword, StringComparison.OrdinalIgnoreCase);
        var path = index >= 0 ? value[(index + keyword.Length)..].Split(';')[0].Trim() : value;
        if (path is ":memory:" or "file::memory:" || path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }
        return Path.GetFullPath(path);
    }
}

/// <summary>平台运营侧的种子配置。角色授予走名册而不是环境变量里的口令，避免把凭据写进部署清单。</summary>
public sealed class OpsOptions
{
    /// <summary>启动时确保这些邮箱对应的已验证账号拥有平台管理员角色。</summary>
    public System.Collections.Generic.List<string> AdminEmails { get; set; } = [];
}

/// <summary>
/// 数据面在线观测配置。域名页的「使用状态／资源状态」原本只是数据库默认值，没有任何东西回写；
/// 打开后控制面定期做两件真实探测，让页面反映线上实况并能自愈：
///   - 使用状态：调用数据面 <c>/api/System/GetAllWebList</c>，域名 Host 命中在线映射即「在线」，否则「离线」；
///   - 资源状态：对 <c>https://{域名}/</c> 做 TLS 握手，取到覆盖该域名、非 ingress 假证书且未过期的证书即「可用」。
///
/// <see cref="DataPlaneBaseUrl"/> 为空表示整块停用（默认），standalone 私有模式与 CI 不依赖数据面。
/// 口令只从部署侧 Secret/环境变量注入，绝不写进清单、日志或命令行。
/// </summary>
public sealed class ObservationOptions
{
    /// <summary>数据面节点 API 根地址，集群内形如 <c>http://fasttunnel:1270</c>；留空停用观测。</summary>
    public string? DataPlaneBaseUrl { get; set; }

    /// <summary>数据面管理台账号（对应 <c>FastTunnel:Api:Accounts[].Name</c>）。</summary>
    public string? DataPlaneAccount { get; set; }

    /// <summary>数据面管理台口令，仅从 Secret 环境变量读入，不进日志与清单。</summary>
    public string? DataPlanePassword { get; set; }

    /// <summary>轮询间隔秒。太短会给数据面与公网 TLS 握手增加无谓压力。</summary>
    public int IntervalSeconds { get; set; } = 30;

    /// <summary>单轮探测的并发上限。逐域名串行会让几十条域名拖满一个间隔。</summary>
    public int MaxConcurrency { get; set; } = 8;
}
