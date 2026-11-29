// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using Microsoft.AspNetCore.Http;

namespace FastTunnel.Core.Tests;

/// <summary>
/// 控制器直接 new 出来时没有 MVC 装配的访问器上下文，用这个把手工的 HttpContext 递进去
/// ——线上走 AddHttpContextAccessor，测试走这里，两条路读到同一份请求上下文。
/// </summary>
internal sealed class FakeHttpContextAccessor(HttpContext context) : IHttpContextAccessor
{
    public HttpContext? HttpContext { get; set; } = context;
}
