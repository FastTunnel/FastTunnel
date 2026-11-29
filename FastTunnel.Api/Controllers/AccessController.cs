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
using System.Threading.Tasks;
using FastTunnel.Api.Models;
using FastTunnel.Core.Config;
using FastTunnel.Core.Configuration;
using FastTunnel.Core.Forwarder.Kestrel;
using FastTunnel.Core.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FastTunnel.Api.Controllers
{
    /// <summary>
    /// 服务端接入闸门：Web 根域名、TCP/UDP 端口白名单、每主体端口上限、自定义域名黑名单、
    /// 访客来源 IP 白名单、可信反代名单。隧道本身仍由客户端声明，这里只管服务端允不允许接。
    ///
    /// 写入落在 <c>config/appsettings.override.json</c>（见 <see cref="AccessGateStore"/>）。
    /// 该文件被配置监听以 reloadOnChange 盯着，而闸门判定处全部读
    /// <c>IOptionsMonitor.CurrentValue</c>（LoginHandler / GuardMiddleware / ClientIpResolver），
    /// 所以保存即生效，不需要重启，也不会影响已在跑的隧道——除非法变更要另走断开逻辑。
    /// </summary>
    public class AccessController : BaseController
    {
        /// <summary>等配置监听看到新文件的时长上限，超时不代表写入失败，只是界面回显可能滞后。</summary>
        private static readonly TimeSpan ReloadWait = TimeSpan.FromMilliseconds(1500);

        private readonly AccessGateStore gates;
        private readonly AuditLog audit;
        private readonly IOptionsMonitor<DefaultServerConfig> options;

        public AccessController(
            AccessGateStore gates, AuditLog audit, IOptionsMonitor<DefaultServerConfig> options,
            IHttpContextAccessor accessor)
            : base(accessor)
        {
            this.gates = gates;
            this.audit = audit;
            this.options = options;
        }

        /// <summary>读取当前有效闸门、覆盖层状态与风险提示。</summary>
        [HttpGet]
        public ApiResponse State()
        {
            ApiResponse.data = Build(reloaded: true);
            return ApiResponse;
        }

        /// <summary>
        /// 增量修改闸门：请求体里没带的字段保持原值。校验不过整笔不写，
        /// 写成功后等一次配置热加载再回读，界面拿到的就是真正生效的值。
        /// </summary>
        [HttpPost]
        public async Task<ApiResponse> Update([FromBody] AccessGatePatch? request)
        {
            if (request == null || !request.PopulatedKeys().Any())
            {
                return Fail("没有要修改的项");
            }

            // 先订阅再落盘，否则可能在订阅之前就已经收到 reload 通知
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = options.OnChange((_, _) => changed.TrySetResult());

            var check = new AccessGateCheck();
            AccessGatePatch merged;
            try
            {
                merged = gates.Apply(request, options.CurrentValue.BinPort, check);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException
                or IOException or UnauthorizedAccessException)
            {
                return Fail(ex.Message);
            }

            var reloaded = await Wait(changed);
            WriteAudit("access.update", Summarize(merged), $"keys={string.Join(",", request.PopulatedKeys())}");
            ApiResponse.data = Build(reloaded, check.Warnings);
            return ApiResponse;
        }

        /// <summary>删除覆盖层，回到手写配置的取值。可逆且不影响其他配置文件。</summary>
        [HttpPost]
        public async Task<ApiResponse> Clear()
        {
            if (!gates.HasOverride)
            {
                return Fail("当前没有覆盖层，接入闸门仍全部来自手写配置");
            }

            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = options.OnChange((_, _) => changed.TrySetResult());

            try
            {
                gates.Clear();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Fail($"删除覆盖层失败：{ex.Message}");
            }

            var reloaded = await Wait(changed);
            WriteAudit("access.clear", gates.RelativeFilePath, "回退到手写配置");
            ApiResponse.data = Build(reloaded);
            return ApiResponse;
        }

        private static async Task<bool> Wait(TaskCompletionSource changed)
            => await Task.WhenAny(changed.Task, Task.Delay(ReloadWait)) == changed.Task;

        /// <summary>把有效值组装成响应。风险项用同一套校验规则现算，界面不必自己判断。</summary>
        private AccessStateResponse Build(bool reloaded, IReadOnlyList<string>? extraWarnings = null)
        {
            var config = options.CurrentValue;
            var effective = new AccessGatePatch
            {
                EnableForward = config.EnableForward,
                WebDomain = config.WebDomain,
                AllowPorts = config.AllowPorts ?? new List<AllowPortOptions>(),
                MaxPortsPerClient = config.MaxPortsPerClient,
                WebDomainBlacklist = config.WebDomainBlacklist ?? Array.Empty<string>(),
                WebAllowAccessIps = config.WebAllowAccessIps ?? Array.Empty<string>(),
                TrustedProxyIps = config.TrustedProxyIps ?? Array.Empty<string>(),
            };

            var check = new AccessGateCheck();
            AccessGateStore.Validate(effective, config.BinPort, check);
            if (!reloaded)
            {
                check.Warnings.Add("覆盖层已落盘，但配置监听在时限内没回读到这次变更，稍后会自动生效；若长期不生效请检查内容根目录权限与杀毒软件的目录监控");
            }

            if (extraWarnings != null)
            {
                check.Warnings.AddRange(extraWarnings);
            }

            // 覆盖层被手工改坏时不能让接口 500：有效值仍来自配置系统，照常回显，
            // 坏文件的事作为风险项列出，运维照着提示去修或删。
            List<string> overridden = new();
            try
            {
                overridden = gates.OverriddenKeys.ToList();
            }
            catch (InvalidDataException ex)
            {
                check.Warnings.Add(ex.Message);
            }

            return new AccessStateResponse
            {
                BinPort = config.BinPort,
                Effective = effective,
                Overridden = overridden,
                HasOverride = gates.HasOverride,
                OverrideFile = gates.RelativeFilePath,
                Warnings = check.Warnings,
                Reloaded = reloaded,
            };
        }

        private static string Summarize(AccessGatePatch merged) => string.Join(" ", merged.PopulatedKeys().Select(key => key switch
        {
            nameof(AccessGatePatch.WebDomain) => $"{key}={merged.WebDomain}",
            nameof(AccessGatePatch.EnableForward) => $"{key}={merged.EnableForward}",
            nameof(AccessGatePatch.MaxPortsPerClient) => $"{key}={merged.MaxPortsPerClient}",
            nameof(AccessGatePatch.AllowPorts) => $"{key}={merged.AllowPorts?.Count ?? 0}项",
            nameof(AccessGatePatch.WebDomainBlacklist) => $"{key}={Count(merged.WebDomainBlacklist)}项",
            nameof(AccessGatePatch.WebAllowAccessIps) => $"{key}={Count(merged.WebAllowAccessIps)}项",
            _ => $"{key}={Count(merged.TrustedProxyIps)}项",
        }));

        private static int Count(string[]? values) => values?.Length ?? 0;

        private void WriteAudit(string action, string subject, string detail)
        {
            var clientIp = RequestAudit.ResolveClientIp(RequestCtx, options.CurrentValue.TrustedProxyIps);

            audit.Write(new AuditEntry
            {
                Action = action,
                ClientIp = clientIp.ToString(),
                Path = RequestCtx.Request.Path,
                Method = HttpMethods.Post,
                Operator = RequestCtx.User?.Identity?.Name ?? "anonymous",
                Detail = $"subject={subject} {detail}",
            });
        }

        private ApiResponse Fail(string message)
        {
            ApiResponse.errorCode = ErrorCodeEnum.Exception;
            ApiResponse.errorMessage = message;
            return ApiResponse;
        }
    }
}
