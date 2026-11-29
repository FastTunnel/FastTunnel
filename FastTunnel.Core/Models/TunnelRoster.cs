// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

#pragma warning disable CS1591

using System;

namespace FastTunnel.Core.Models;

/// <summary>
/// 数据面下发给单个客户端的隧道名册：该主体应当建立的 Webs（子域名映射）与 Forwards（端口映射）。
///
/// 这是「配置放在服务端」的最小落地：客户端登录后按 token 领取，把自己该开的隧道自动补齐，
/// 不必再逐台手写 <c>appsettings.json</c>。服务端没有为这个 token 配置任何条目时返回空名册，
/// 客户端据此回退到本地配置，因此既有部署的行为一字不变。形状与登录消息里的
/// Webs/Forwards 一致，复用同一组模型与 AOT 登记。
/// </summary>
public sealed class TunnelRoster
{
    public WebConfig[] Webs { get; set; } = Array.Empty<WebConfig>();

    public ForwardConfig[] Forwards { get; set; } = Array.Empty<ForwardConfig>();
}
