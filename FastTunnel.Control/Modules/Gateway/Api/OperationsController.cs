// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules.Gateway.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FastTunnel.Control.Modules.Gateway.Api;

/// <summary>
/// 后台操作查询。DNS 检查、证书签发与续期都是异步作业，接口只回「已受理」，
/// 页面用这里轮询进度；作业只能由资源所在工作空间读取，跨租户按 404 处理。
/// </summary>
[ApiController]
[Route("v1/operations")]
[Authorize(Policy = AuthSchemes.Any)]
public sealed class OperationsController(OperationService operations) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? tenantId, [FromQuery] string? state, CancellationToken token) =>
        Ok(new { items = await operations.ListAsync(Caller, tenantId, state, token) });

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(string id, [FromQuery] string? tenantId, CancellationToken token) =>
        Ok(await operations.GetAsync(Caller, tenantId, id, token));

    private Caller Caller => new(User);
}
