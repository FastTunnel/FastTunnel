// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Linq;
using FastTunnel.Api.Models;
using FastTunnel.Core.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace FastTunnel.Api.Controllers
{
    public class SystemController : BaseController
    {
        readonly FastTunnelServer fastTunnelServer;

        public SystemController(FastTunnelServer fastTunnelServer, IHttpContextAccessor accessor)
            : base(accessor)
        {
            this.fastTunnelServer = fastTunnelServer;
        }

        /// <summary>
        /// 获取当前等待响应的请求数
        /// </summary>
        /// <returns></returns>
        [HttpGet]
        [Obsolete("使用 GetResponseTempList 替换")]
        public ApiResponse GetResponseTempCount()
        {
            ApiResponse.data = fastTunnelServer.ResponseTasks.Count;
            return ApiResponse;
        }

        /// <summary>
        /// 获取当前等待响应的请求
        /// </summary>
        /// <returns></returns>
        [HttpGet]
        public ApiResponse GetResponseTempList()
        {
            ApiResponse.data = new ResponseTaskListView(
                fastTunnelServer.ResponseTasks.Count,
                fastTunnelServer.ResponseTasks.Select(x => new KeyRowView(x.Key)).ToArray());

            return ApiResponse;
        }

        /// <summary>
        /// 获取当前映射的所有站点信息
        /// </summary>
        /// <returns></returns>
        [HttpGet]
        public ApiResponse GetAllWebList()
        {
            var webs = fastTunnelServer.SnapshotWebs();
            ApiResponse.data = new WebMappingListView(
                webs.Length,
                webs.Select(x => new WebMappingRowView(
                    x.Host,
                    x.WebConfig.LocalIp,
                    x.WebConfig.LocalPort,
                    x.WebConfig.Group,
                    x.GroupRef?.MemberCount ?? 1,
                    x.Client?.Subject)).ToArray());

            return ApiResponse;
        }

        /// <summary>
        /// 获取服务端配置信息
        /// </summary>
        /// <returns></returns>
        [HttpGet]
        public ApiResponse GetServerOption()
        {
            // 直接回 CurrentValue：以前写的是 ServerOption 这个 IOptionsMonitor 本身，
            // 反射序列化时它恰好带出一个 currentValue 属性，NativeAOT 下则整个查不到元数据、回成空 body。
            ApiResponse.data = fastTunnelServer.ServerOption.CurrentValue;
            return ApiResponse;
        }

        /// <summary>
        /// 获取所有端口转发映射列表
        /// </summary>
        /// <returns></returns>
        [HttpGet]
        public ApiResponse GetAllForwardList()
        {
            ApiResponse.data = new ForwardMappingListView(
                fastTunnelServer.ForwardList.Count,
                fastTunnelServer.ForwardList.Select(x => new ForwardMappingRowView(
                    x.Key,
                    x.Value.SSHConfig.LocalIp,
                    x.Value.SSHConfig.LocalPort,
                    x.Value.SSHConfig.RemotePort,
                    x.Value.SSHConfig.Protocol.ToString(),
                    x.Value.TenantId)).ToArray());

            return ApiResponse;
        }

        /// <summary>
        /// 获取当前在线客户端数量（并入云 mesh 心跳设备，与概览一致）。
        /// </summary>
        /// <returns></returns>
        [HttpGet]
        public ApiResponse GetOnlineClientCount()
        {
            ApiResponse.data = fastTunnelServer.BuildOnlineSummary().ClientsOnline;
            return ApiResponse;
        }

        /// <summary>
        /// 两层在线聚合：在线用户数、在线客户端会话总数，以及每个用户名下的在线客户端明细
        /// （设备号 / 来源 IP / 协议版本）。一个账号多设备时，这里能看到「1 用户 / N 客户端」。
        /// </summary>
        /// <returns></returns>
        [HttpGet]
        public ApiResponse GetOnlineSummary()
        {
            ApiResponse.data = fastTunnelServer.BuildOnlineSummary();
            return ApiResponse;
        }
    }
}
