// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using FastTunnel.Core.Forwarder.Kestrel;
using Microsoft.AspNetCore.Http;

namespace FastTunnel.Api.Models;

/// <summary>
/// 审计取访客 IP 的统一口径：只有来自 <c>TrustedProxyIps</c> 的请求才采信转发头。
/// 上下文请传 <c>BaseController.RequestCtx</c>，理由见那里。
/// </summary>
internal static class RequestAudit
{
    public static IPAddress ResolveClientIp(HttpContext ctx, string[]? trustedProxyIps) =>
        ClientIpResolver.Resolve(
            ctx.Connection.RemoteIpAddress,
            ctx.Request.Headers.ToDictionary(x => x.Key, x => x.Value.ToString(), StringComparer.OrdinalIgnoreCase),
            trustedProxyIps);
}
