// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using FastTunnel.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace FastTunnel.Api.Controllers
{
    [Authorize]
    [Route("api/[controller]/[action]")]
    [ApiController]
    public class BaseController : ControllerBase
    {
        private readonly IHttpContextAccessor accessor;

        public BaseController(IHttpContextAccessor accessor) => this.accessor = accessor;

        protected ApiResponse ApiResponse = new ApiResponse();

        /// <summary>
        /// 当前请求上下文。
        ///
        /// 不能用 <see cref="ControllerBase.HttpContext"/>：NativeAOT 发布包里 MVC 给控制器实例装配
        /// 属性用的 ControllerPropertyActivator 依赖运行期 Expression/反射，被裁剪后只剩一个空的
        /// ControllerContext（HttpContext、ActionDescriptor、RouteData 全为 null），于是
        /// HttpContext.Connection / Request.Headers 一律抛 NullReferenceException——框架依赖包正常，
        /// 同一个 AOT 二进制的 MinimalAPI 端点也正常，因为 MVC 自己那份上下文是好的（模型绑定、
        /// 结果执行、[Authorize] 都走它）。GenericWebHostService 写进 AsyncLocal 的那份才是真的。
        /// </summary>
        protected HttpContext RequestCtx => accessor.HttpContext ?? HttpContext;
    }
}
