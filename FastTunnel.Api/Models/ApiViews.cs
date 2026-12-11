// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using FastTunnel.Core.Security;

namespace FastTunnel.Api.Models
{
    // 管理台接口的返回形状。原先这些位置写的是匿名对象，NativeAOT 下 System.Text.Json
    // 只能静态分析、不能反射建元数据（见 ApiJsonContext），所以一律换成具名 record。
    // 属性名与顺序保持和当初的匿名对象一致，camelCase 策略下 wire 格式不变。

    public sealed record PeerCredentialView(string Id, string Name, string Token);

    public sealed record PeerTicketView(Guid Id, string Code, DateTimeOffset Expires);

    public sealed record PeerDeviceView(
        string Id,
        string Name,
        bool Enabled,
        DateTimeOffset EnrolledAt,
        DateTimeOffset LastSeen,
        string TokenFingerprint);

    public sealed record PeerGrantsView(
        string Id,
        bool Enabled,
        IReadOnlyList<PeerAccess> Serve,
        IReadOnlyList<PeerAccess> Reach);

    public sealed record RemovedView(bool Removed);

    public sealed record ChangedView(bool Changed);

    public sealed record UnbannedView(bool Unbanned);

    public sealed record BanOutcomeView(
        BanRecord? Record,
        int AffectedHosts,
        int DisconnectedClients);

    public sealed record ApiErrorView(string Error);

    public sealed record HealthRejectedView(long Banned, long Allowlist);

    public sealed record HealthBytesView(long Inbound, long Outbound);

    public sealed record HealthCredentialsView(int Named, int Legacy, IReadOnlyList<string> Warnings);

    public sealed record HealthResponseView(
        string Status,
        double UptimeSeconds,
        string Version,
        int ClientsOnline,
        int UsersOnline,
        int WebMappings,
        int ForwardMappings,
        long ActiveConnections,
        int PendingSwaps,
        int ProxyCount,
        long RequestsTotal,
        HealthRejectedView Rejected,
        HealthBytesView Bytes,
        HealthCredentialsView Credentials);

    public sealed record TrafficProxyView(
        string Proxy,
        string Client,
        long BytesIn,
        long BytesOut,
        long BytesTotal,
        long ConnectionsTotal,
        long ActiveConnections,
        double ThrottleDelaySeconds,
        long LimitBytesPerSecond,
        DateTimeOffset FirstSeenUtc);

    public sealed record TrafficView(
        double UptimeSeconds,
        long TotalBytesIn,
        long TotalBytesOut,
        long RequestsTotal,
        long RejectedBanned,
        long RejectedAllowlist,
        long ActiveConnections,
        double ThrottleDelaySeconds,
        IReadOnlyList<TrafficProxyView> Proxies);

    public sealed record KeyRowView(Guid Key);

    public sealed record ResponseTaskListView(int Count, IReadOnlyList<KeyRowView> Rows);

    public sealed record WebMappingRowView(string Host, string LocalIp, int LocalPort, string? Group, int GroupMembers, string? Subject = null);

    public sealed record WebMappingListView(int Count, IReadOnlyList<WebMappingRowView> Rows);

    public sealed record ForwardMappingRowView(int Key, string LocalIp, int LocalPort, int RemotePort, string Protocol, string? TenantId = null);

    public sealed record ForwardMappingListView(int Count, IReadOnlyList<ForwardMappingRowView> Rows);
}
