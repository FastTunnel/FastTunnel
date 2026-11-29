// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

#pragma warning disable CS1591

using System.Collections.Generic;
using FastTunnel.Core.Config;
using FastTunnel.Core.Configuration;

namespace FastTunnel.Api.Models
{
    /// <summary>当前接入闸门全貌：有效值 + 哪些项来自管理台覆盖层。</summary>
    public class AccessStateResponse
    {
        /// <summary>控制端口，转发端口与它冲突时会被拒绝。</summary>
        public int BinPort { get; set; }

        /// <summary>
        /// 正在生效的闸门值（手写配置与覆盖层合并后的结果）。字段全都被填充，
        /// 所以借用补丁类型：<c>null</c> 在这里的含义是「配置里就没这一项」，而不是「不改」。
        /// </summary>
        public AccessGatePatch Effective { get; set; } = new();

        /// <summary>覆盖层里写了哪些键，用于界面上标出「这项是管理台改的」。</summary>
        public List<string> Overridden { get; set; } = new();

        /// <summary>覆盖层文件是否存在。</summary>
        public bool HasOverride { get; set; }

        /// <summary>覆盖层相对内容根的路径，便于运维直接手工编辑或删除。</summary>
        public string OverrideFile { get; set; } = string.Empty;

        /// <summary>当前有效值里值得提醒的配置隐患，不阻断运行。</summary>
        public List<string> Warnings { get; set; } = new();

        /// <summary>
        /// 写入后覆盖层是否已被配置热加载看到。为 <c>false</c> 时界面应提示稍后自动刷新，
        /// 而不是「保存失败」。
        /// </summary>
        public bool Reloaded { get; set; } = true;
    }
}
