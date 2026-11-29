// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using FastTunnel.Core.Config;
using FastTunnel.Core.Handlers.Server;
using FastTunnel.Core.Protocol;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FastTunnel.Core.Configuration;

/// <summary>
/// 管理台可改的接入闸门。每个字段 <c>null</c> 表示「本次不改」；
/// 数组字段给出空数组表示显式清空（即不限制），与「不改」是两回事。
/// </summary>
public sealed class AccessGatePatch
{
    /// <summary>是否允许客户端声明裸 TCP/UDP 端口转发。</summary>
    public bool? EnableForward { get; set; }

    /// <summary>Web 穿透的根域名；客户端映射按 <c>${SubDomain}.${WebDomain}</c> 命中。</summary>
    public string? WebDomain { get; set; }

    /// <summary>TCP/UDP 转发的公网端口白名单，空列表表示不限制。</summary>
    public List<AllowPortOptions>? AllowPorts { get; set; }

    /// <summary>单个主体最多占用的转发端口数，0 表示不限制。</summary>
    public int? MaxPortsPerClient { get; set; }

    /// <summary>自定义域名（客户端 Webs[].WWW）黑名单。</summary>
    public string[]? WebDomainBlacklist { get; set; }

    /// <summary>公网访客来源 IP 白名单（IP 或 CIDR）。</summary>
    public string[]? WebAllowAccessIps { get; set; }

    /// <summary>可信反向代理 IP / CIDR，只有来自这些地址才采信转发头。</summary>
    public string[]? TrustedProxyIps { get; set; }

    /// <summary>本次补丁实际带了哪些项，供审计与界面回显。</summary>
    public IEnumerable<string> PopulatedKeys()
    {
        if (EnableForward.HasValue) yield return nameof(EnableForward);
        if (WebDomain != null) yield return nameof(WebDomain);
        if (AllowPorts != null) yield return nameof(AllowPorts);
        if (MaxPortsPerClient.HasValue) yield return nameof(MaxPortsPerClient);
        if (WebDomainBlacklist != null) yield return nameof(WebDomainBlacklist);
        if (WebAllowAccessIps != null) yield return nameof(WebAllowAccessIps);
        if (TrustedProxyIps != null) yield return nameof(TrustedProxyIps);
    }

    internal static AccessGatePatch Merge(AccessGatePatch? basePatch, AccessGatePatch patch) => new()
    {
        EnableForward = patch.EnableForward ?? basePatch?.EnableForward,
        WebDomain = patch.WebDomain ?? basePatch?.WebDomain,
        AllowPorts = patch.AllowPorts ?? basePatch?.AllowPorts,
        MaxPortsPerClient = patch.MaxPortsPerClient ?? basePatch?.MaxPortsPerClient,
        WebDomainBlacklist = patch.WebDomainBlacklist ?? basePatch?.WebDomainBlacklist,
        WebAllowAccessIps = patch.WebAllowAccessIps ?? basePatch?.WebAllowAccessIps,
        TrustedProxyIps = patch.TrustedProxyIps ?? basePatch?.TrustedProxyIps,
    };
}

/// <summary>覆盖层文件的根对象，键名必须与配置绑定一致（FastTunnel 段）。</summary>
public sealed class AccessOverrideFile
{
    public AccessGatePatch FastTunnel { get; set; } = new();
}

/// <summary>闸门校验结果：<see cref="Errors"/> 阻断写入，<see cref="Warnings"/> 只提示。</summary>
public sealed class AccessGateCheck
{
    public List<string> Errors { get; } = new();

    public List<string> Warnings { get; } = new();

    public bool Ok => Errors.Count == 0;
}

/// <summary>
/// 管理台写入的接入闸门覆盖层，落在 <c>config/appsettings.override.json</c>。
///
/// 为什么单独一个文件：配置加载顺序是 appsettings.json → appsettings.ini →
/// 环境变体 → 本文件，所以覆盖层天然压过手写配置，也不需要用户去改自己的文件；
/// 删掉这个文件就完全回到手写配置，是可逆的。只用 JSON 是因为 AllowPorts 是对象数组，
/// INI 表达不了。
///
/// 写盘用「临时文件 + Replace」：这个文件被配置监听器 reloadOnChange 盯着，
/// 先删后建会让监听器读到一次「文件不存在」，Replace 没有这个窗口。
/// </summary>
public sealed class AccessGateStore
{
    private const string ConfigDirectory = "config";

    private static readonly JsonSerializerOptions JsonOptions = AccessJsonContext.Default.Options;

    private readonly IHostEnvironment environment;
    private readonly ILogger<AccessGateStore> logger;
    private readonly object gate = new();

    public AccessGateStore(IHostEnvironment environment, ILogger<AccessGateStore> logger)
    {
        this.environment = environment;
        this.logger = logger;
    }

    /// <summary>覆盖层文件的绝对路径（相对内容根，与配置加载器同一套解析）。</summary>
    public string FilePath => Path.Combine(
        environment.ContentRootPath, ConfigDirectory, FastTunnelConfigBuilderExtensions.OverrideFileName);

    /// <summary>相对内容根的路径，给界面和日志定位文件用（配置加载器用的就是这个相对写法）。</summary>
    public string RelativeFilePath => Path
        .GetRelativePath(environment.ContentRootPath, FilePath)
        .Replace('\\', '/');

    public bool HasOverride
    {
        get { lock (gate) return File.Exists(FilePath); }
    }

    /// <summary>覆盖层里实际写了哪些键（不含被删掉的文件）。</summary>
    public IReadOnlyList<string> OverriddenKeys
    {
        get
        {
            var current = Read();
            return current == null ? Array.Empty<string>() : current.PopulatedKeys().ToArray();
        }
    }

    /// <summary>读覆盖层。文件不存在返回 null；内容损坏抛 <see cref="InvalidDataException"/>。</summary>
    public AccessGatePatch? Read()
    {
        lock (gate)
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<AccessOverrideFile>(
                    File.ReadAllText(FilePath, Encoding.UTF8), JsonOptions)?.FastTunnel ?? new AccessGatePatch();
            }
            catch (Exception ex)
            {
                throw new InvalidDataException(
                    $"{Path.GetFileName(FilePath)} 读不出来（{ex.GetType().Name}），先手工修正或删除该文件再试", ex);
            }
        }
    }

    /// <summary>
    /// 合并补丁并写盘。返回合并后的覆盖层；校验不过时抛 <see cref="ArgumentException"/>，
    /// 文件保持原样。
    /// </summary>
    public AccessGatePatch Apply(AccessGatePatch patch, int binPort, AccessGateCheck check)
    {
        if (patch == null)
        {
            throw new ArgumentNullException(nameof(patch));
        }

        lock (gate)
        {
            var merged = AccessGatePatch.Merge(Read(), patch);
            Normalize(merged, check);
            Validate(merged, binPort, check);
            if (!check.Ok)
            {
                throw new ArgumentException(string.Join("；", check.Errors), nameof(patch));
            }

            Write(merged);
            return merged;
        }
    }

    /// <summary>删除覆盖层，回到手写配置。返回是否真的删掉了文件。</summary>
    public bool Clear()
    {
        lock (gate)
        {
            if (!File.Exists(FilePath))
            {
                return false;
            }

            File.Delete(FilePath);
            logger.LogInformation("已删除接入闸门覆盖层：{File}", FilePath);
            return true;
        }
    }

    private void Write(AccessGatePatch merged)
    {
        var directory = Path.GetDirectoryName(FilePath)!;
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var text = JsonSerializer.Serialize(new AccessOverrideFile { FastTunnel = merged }, JsonOptions);
        var temp = FilePath + ".tmp";
        // 不写 BOM：这个文件是给人看的，带 BOM 时部分编辑器与 diff 工具会显示成乱码前缀
        File.WriteAllText(temp, text, new UTF8Encoding(false));

        try
        {
            if (File.Exists(FilePath))
            {
                File.Replace(temp, FilePath, null);
            }
            else
            {
                File.Move(temp, FilePath);
            }
        }
        finally
        {
            // Replace/Move 失败时把临时文件清掉，别在配置目录里留垃圾
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch (IOException) { /* 已被替换掉，忽略 */ }
            }
        }

        logger.LogInformation("接入闸门已写入覆盖层：{File}", FilePath);
    }

    /// <summary>
    /// 写盘前归一化。域名最终由 HostNameValidator 在客户端登录时比较，那里是小写、去尾点的口径；
    /// 覆盖层若不先按同一口径落盘，界面回显就会和实际准入结果不一致。
    /// </summary>
    private static void Normalize(AccessGatePatch patch, AccessGateCheck check)
    {
        if (patch.WebDomain is { Length: > 0 }
            && HostNameValidator.TryNormalize(patch.WebDomain, out var normalized)
            && !string.Equals(normalized, patch.WebDomain, StringComparison.Ordinal))
        {
            check.Warnings.Add($"WebDomain 已按 {normalized} 归一化写入");
            patch.WebDomain = normalized;
        }

        if (patch.WebDomainBlacklist != null)
        {
            patch.WebDomainBlacklist = Keep(patch.WebDomainBlacklist, x => x.ToLowerInvariant());
        }

        patch.WebAllowAccessIps = Keep(patch.WebAllowAccessIps);
        patch.TrustedProxyIps = Keep(patch.TrustedProxyIps);
    }

    /// <summary>去空白、丢空项；调用方给空数组仍表示「显式清空」，不会被这里变成 null。</summary>
    private static string[]? Keep(string[]? values, Func<string, string>? transform = null)
    {
        if (values == null)
        {
            return null;
        }

        var result = new List<string>(values.Length);
        foreach (var value in values)
        {
            var text = (value ?? string.Empty).Trim();
            if (text.Length > 0)
            {
                result.Add(transform == null ? text : transform(text));
            }
        }

        return result.ToArray();
    }

    /// <summary>
    /// 校验合并后的闸门值。这里只做「写下去会不会让服务端行为出人意料」的判断，
    /// 域名与端口的实际准入仍由 HostNameValidator / PortPolicy 在登录时执行。
    /// </summary>
    public static void Validate(AccessGatePatch patch, int binPort, AccessGateCheck check)
    {
        if (patch.WebDomain != null)
        {
            if (patch.WebDomain.Length == 0)
            {
                check.Warnings.Add("WebDomain 已清空：客户端声明的 Web 映射会全部被拒绝登记，只有 TCP/UDP 转发可用");
            }
            else if (!HostNameValidator.TryNormalize(patch.WebDomain, out _))
            {
                check.Errors.Add($"WebDomain 非法：{patch.WebDomain}（需要两级以上的正常域名，且不能以 .local/.test/.internal 这类保留后缀结尾）");
            }
        }

        if (patch.MaxPortsPerClient is < 0)
        {
            check.Errors.Add("MaxPortsPerClient 不能为负数（0 表示不限制）");
        }

        if (patch.AllowPorts != null)
        {
            if (patch.AllowPorts.Count == 0 && patch.EnableForward != false)
            {
                check.Warnings.Add("AllowPorts 为空且未关闭端口转发：任何客户端都能登记任意公网端口，公网节点建议显式放行段");
            }

            foreach (var rule in patch.AllowPorts)
            {
                if (rule == null)
                {
                    check.Errors.Add("AllowPorts 里有空条目");
                    continue;
                }

                var single = rule.Single != 0;
                var range = rule.Start != 0 || rule.End != 0;
                if (!single && !range)
                {
                    check.Errors.Add("AllowPorts 条目要么填 Single，要么填 Start+End");
                    continue;
                }

                if (single && rule.Single is < 1 or > 65535)
                {
                    check.Errors.Add($"AllowPorts Single={rule.Single} 超出 1–65535");
                }

                if (range)
                {
                    if (rule.Start is < 1 or > 65535 || rule.End is < 1 or > 65535 || rule.Start > rule.End)
                    {
                        check.Errors.Add($"AllowPorts 范围 {rule.Start}-{rule.End} 非法（须 1–65535 且 Start ≤ End）");
                    }

                    if (rule.Start <= binPort && rule.End >= binPort)
                    {
                        check.Warnings.Add($"放行段 {rule.Start}-{rule.End} 含控制端口 {binPort}：该端口本身不可被转发占用");
                    }
                }
            }
        }

        if (patch.WebDomainBlacklist != null)
        {
            foreach (var entry in patch.WebDomainBlacklist)
            {
                if (string.IsNullOrWhiteSpace(entry))
                {
                    check.Errors.Add("WebDomainBlacklist 里有空条目");
                    continue;
                }

                var bare = entry.Trim().StartsWith('.') ? entry.Trim()[1..] : entry.Trim();
                if (!HostNameValidator.TryNormalize(bare, out _))
                {
                    check.Errors.Add($"WebDomainBlacklist 条目非法：{entry}（支持精确域名或 .后缀，后缀含全部子域）");
                }
            }
        }

        foreach (var (name, values) in new[]
                 {
                     ("WebAllowAccessIps", patch.WebAllowAccessIps),
                     ("TrustedProxyIps", patch.TrustedProxyIps),
                 })
        {
            if (values == null)
            {
                continue;
            }

            foreach (var entry in values)
            {
                if (!IsValidIpOrCidr(entry))
                {
                    check.Errors.Add($"{name} 条目非法：{entry}（只接受 IP 或 CIDR，如 192.168.0.0/24）");
                }
            }

            if (name == "TrustedProxyIps" && values.Any(x => x?.Trim() == "0.0.0.0/0"))
            {
                check.Warnings.Add("TrustedProxyIps 配了全网段：任何人都能伪造 X-Forwarded-For，审计与封禁会失真");
            }

            if (name == "WebAllowAccessIps" && values.Length == 0)
            {
                check.Warnings.Add("WebAllowAccessIps 已清空：所有访客都能访问已映射站点");
            }
        }
    }

    private static bool IsValidIpOrCidr(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var text = raw.Trim();
        var slash = text.IndexOf('/');
        var host = slash < 0 ? text : text[..slash];
        if (!IPAddress.TryParse(host, out var address))
        {
            return false;
        }

        if (slash < 0)
        {
            return true;
        }

        if (!int.TryParse(text[(slash + 1)..], out var prefix) || prefix < 0)
        {
            return false;
        }

        return address.AddressFamily switch
        {
            System.Net.Sockets.AddressFamily.InterNetwork => prefix <= 32,
            System.Net.Sockets.AddressFamily.InterNetworkV6 => prefix <= 128,
            _ => false,
        };
    }
}
