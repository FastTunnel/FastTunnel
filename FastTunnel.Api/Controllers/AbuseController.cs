// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

#pragma warning disable CS1591

using System;
using System.Linq;
using FastTunnel.Api.Models;
using FastTunnel.Core.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace FastTunnel.Api.Controllers
{
    /// <summary>
    /// 访问阻断处置接口，全部要求 JWT。
    /// 运维可直接请求 block / permanent 级别，permanent 配合留空到期时间即不自动恢复。
    /// </summary>
    public class AbuseController : BaseController
    {
        private readonly BanService banService;
        private readonly BanRegistry registry;
        private readonly AuditLog audit;

        public AbuseController(
            BanService banService, BanRegistry registry, AuditLog audit,
            IHttpContextAccessor accessor)
            : base(accessor)
        {
            this.banService = banService;
            this.registry = registry;
            this.audit = audit;
        }

        /// <summary>熔断：按 token / host 立即停止传输、撤销映射、断开会话并留证。</summary>
        [HttpPost]
        public ApiResponse Ban([FromBody] BanRequest request)
        {
            if (request == null || !TryParseSubjectType(request.SubjectType, out var subjectType))
            {
                return Fail("SubjectType 必须是 token / host / account");
            }

            if (string.IsNullOrWhiteSpace(request.Subject))
            {
                return Fail("Subject 不能为空");
            }

            var command = new BanCommand
            {
                SubjectType = subjectType,
                Subject = request.Subject,
                Reason = request.Reason,
                RuleId = request.RuleId,
                Score = request.Score,
                EvidenceId = request.EvidenceId,
                ExpiresAt = request.ExpiresMinutes is > 0
                    ? DateTimeOffset.UtcNow.AddMinutes(request.ExpiresMinutes.Value)
                    : null,
                RequestedLevel = ParseLevel(request.Level),
                Operator = Operator(),
                ClientIp = request.ClientIp,
                Host = request.Host,
                Path = request.Path,
                Method = request.Method,
                TokenFingerprint = BanRegistry.Fingerprint(request.Token),
            };

            var result = banService.Ban(command);
            if (!result.Success)
            {
                return Fail(result.Error ?? "封禁失败");
            }

            ApiResponse.data = new BanOutcomeView(
                result.Record,
                result.AffectedHosts,
                result.DisconnectedClients);
            return ApiResponse;
        }

        /// <summary>解封：主体与同组关联域名一起移除。</summary>
        [HttpPost]
        public ApiResponse Unban([FromBody] UnbanRequest request)
        {
            if (request == null || !TryParseSubjectType(request.SubjectType, out var subjectType))
            {
                return Fail("SubjectType 必须是 token / host / account");
            }

            var result = banService.Unban(subjectType, request?.Subject ?? string.Empty, Operator(), request?.Reason);
            if (!result.Success)
            {
                return Fail(result.Error ?? "解封失败");
            }

            ApiResponse.data = new UnbannedView(true);
            return ApiResponse;
        }

        /// <summary>当前生效与历史的封禁 / 观察记录。</summary>
        [HttpGet]
        public ApiResponse List()
        {
            ApiResponse.data = registry.Snapshot().ToArray();
            return ApiResponse;
        }

        /// <summary>审计检索（倒序分页）。</summary>
        [HttpGet]
        public ApiResponse Audit(int skip = 0, int take = 100, string host = null, string action = null)
        {
            ApiResponse.data = audit.Query(skip, take, host, action);
            return ApiResponse;
        }

        private string Operator() => RequestCtx.User?.Identity?.Name ?? "api";

        private ApiResponse Fail(string message)
        {
            ApiResponse.errorCode = ErrorCodeEnum.Exception;
            ApiResponse.errorMessage = message;
            return ApiResponse;
        }

        private static bool TryParseSubjectType(string? value, out BanSubjectType type)
        {
            switch (value?.Trim().ToLowerInvariant())
            {
                case "token":
                    type = BanSubjectType.Token;
                    return true;
                case "host":
                case "domain":
                    type = BanSubjectType.Host;
                    return true;
                case "account":
                    type = BanSubjectType.Account;
                    return true;
                default:
                    type = BanSubjectType.Host;
                    return false;
            }
        }

        private static BanLevel ParseLevel(string? value)
            => value?.Trim().ToLowerInvariant() switch
            {
                "observe" => BanLevel.Observe,
                "throttle" => BanLevel.Throttle,
                "permanent" => BanLevel.Permanent,
                _ => BanLevel.Block,
            };
    }
}
