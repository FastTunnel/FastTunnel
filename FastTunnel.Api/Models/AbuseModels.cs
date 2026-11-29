// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

#pragma warning disable CS1591

namespace FastTunnel.Api.Models
{
    /// <summary>
    /// 封禁请求。SubjectType: token / host / account。
    /// 除 Subject 外的字段都可省略：这里必须声明为可空，否则 MVC 的「不可引用类型即必填」
    /// 隐式校验会在进控制器之前就把只带 Subject 的常规请求判成 400，
    /// 绕开本 API 统一的 errorCode 信封。
    /// </summary>
    public class BanRequest
    {
        public string SubjectType { get; set; } = "host";

        public string? Subject { get; set; }

        public string? Reason { get; set; }

        public string? RuleId { get; set; }

        public double Score { get; set; }

        public string? EvidenceId { get; set; }

        /// <summary>留空表示不自动到期，需运维手动解封。</summary>
        public int? ExpiresMinutes { get; set; }

        /// <summary>observe / throttle / block / permanent。</summary>
        public string Level { get; set; } = "block";

        // 证据字段，随审计日志留存
        public string? ClientIp { get; set; }

        public string? Host { get; set; }

        public string? Path { get; set; }

        public string? Method { get; set; }

        /// <summary>原始 token，只在内存里用于生成指纹，不写日志。</summary>
        public string? Token { get; set; }
    }

    public class UnbanRequest
    {
        public string SubjectType { get; set; } = "host";

        public string? Subject { get; set; }

        public string? Reason { get; set; }
    }
}
