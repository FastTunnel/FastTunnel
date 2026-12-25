// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

#nullable enable

using System;
using System.Collections.Generic;
using FastTunnel.Core.Config;

namespace FastTunnel.Core.Security
{
    /// <summary>
    /// 启动期拒绝发行包里的占位密钥与演示账号原样上线。
    /// 这两类值在公开仓库里可见，保留它们等于把 API 认证交给任何读过仓库的人。
    /// </summary>
    public static class ApiDefaultsGuard
    {
        /// <summary>历史发行版（v2.0.3–v2.1.1）的默认配置里带过这个真实签名密钥。</summary>
        public const string LegacyHardcodedKey = "This is IssuerSigningKey";

        /// <summary>当前 appsettings 模板里要求部署时替换的占位前缀。</summary>
        public const string PlaceholderKeyPrefix = "CHANGE_ME";

        private const string Header = "API 配置保留了发行包默认值，拒绝启动";
        private const string KeyHint = "openssl rand -base64 48";

        /// <summary>校验 API 配置；生产环境发现问题时抛出异常阻止启动，开发环境仅告警。</summary>
        public static void Validate(DefaultServerConfig? config, bool isDevelopment = false)
        {
            var problems = CollectProblems(config);
            if (problems.Count == 0)
            {
                return;
            }

            if (isDevelopment)
            {
                // 仓库自带的 config/appsettings.json 就是占位值，开发环境照旧起步，只提醒。
                // 生产（默认 ASPNETCORE_ENVIRONMENT=Production）没有这条退路。
                Console.WriteLine($"[WRN] {Header}（开发环境放行）：\n  - {string.Join("\n  - ", problems)}");
                return;
            }

            throw new InvalidOperationException($"{Header}：\n  - {string.Join("\n  - ", problems)}\n生成密钥：{KeyHint}");
        }

        /// <summary>收集配置中不应原样上线的默认值问题。</summary>
        public static IReadOnlyList<string> CollectProblems(DefaultServerConfig? config)
        {
            var problems = new List<string>();
            if (config?.Api != null)
            {
                CollectJwtProblems(config.Api.JWT, problems);
                CollectAccountProblems(config.Api.Accounts, problems);
            }

            return problems;
        }

        private static void CollectJwtProblems(DefaultServerConfig.JWTOptions? jwt, List<string> problems)
        {
            if (jwt == null)
            {
                return;
            }

            var key = jwt.IssuerSigningKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                problems.Add("FastTunnel:Api:JWT:IssuerSigningKey 为空，无法签发与校验令牌");
            }
            else if (key.StartsWith(PlaceholderKeyPrefix, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add("FastTunnel:Api:JWT:IssuerSigningKey 还是模板占位值，部署前必须换成自己的随机串");
            }
            else if (string.Equals(key, LegacyHardcodedKey, StringComparison.Ordinal))
            {
                problems.Add("FastTunnel:Api:JWT:IssuerSigningKey 是旧发行版公开过的硬编码密钥，任何人都能凭它伪造令牌");
            }
            else if (System.Text.Encoding.UTF8.GetByteCount(key) < 32)
            {
                problems.Add("FastTunnel:Api:JWT:IssuerSigningKey 不足 32 字节（HS256 要求 256 位密钥）");
            }
        }

        private static void CollectAccountProblems(DefaultServerConfig.Account[]? accounts, List<string> problems)
        {
            foreach (var account in accounts ?? Array.Empty<DefaultServerConfig.Account>())
            {
                if (string.Equals(account.Name, "admin", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(account.Password, "admin123", StringComparison.Ordinal))
                {
                    problems.Add($"FastTunnel:Api:Accounts 里仍是从未改过的演示账号 {account.Name}/admin123");
                }
            }
        }
    }
}
