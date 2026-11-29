// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System.Text.Json;
using System.Text.Json.Serialization;

namespace FastTunnel.Contracts;

/// <summary>
/// 控制面契约的 NativeAOT 序列化元数据。
///
/// 数据面节点要能继续出 NativeAOT 包，而节点与客户端都会读写这些 DTO：源生成清单
/// 缺一条，AOT 包上就是运行时抛 <c>NotSupportedException</c>，框架依赖包却一切正常。
/// 因此新增契约类型必须同步登记到这里，数组形状也要单列（同 ApiJsonContext 的口径）。
///
/// 命名策略取 camelCase，与管理台 HTTP 接口一致；枚举按数字序列化，避免两端
/// 因大小写策略不同而解出默认值。
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DeviceDto))]
[JsonSerializable(typeof(DeviceDto[]))]
[JsonSerializable(typeof(EdgeDto))]
[JsonSerializable(typeof(EdgeDto[]))]
[JsonSerializable(typeof(AclRuleDto))]
[JsonSerializable(typeof(AclRuleDto[]))]
[JsonSerializable(typeof(TenantQuotaDto))]
[JsonSerializable(typeof(TenantPolicy))]
[JsonSerializable(typeof(TenantPolicy[]))]
[JsonSerializable(typeof(NodeHelloRequest))]
[JsonSerializable(typeof(NodeHelloResponse))]
[JsonSerializable(typeof(NodeHeartbeatRequest))]
[JsonSerializable(typeof(NodeHeartbeatResponse))]
[JsonSerializable(typeof(SnapshotRequest))]
[JsonSerializable(typeof(PolicySnapshot))]
[JsonSerializable(typeof(LeaseRequest))]
[JsonSerializable(typeof(LeaseResponse))]
[JsonSerializable(typeof(UsageItem))]
[JsonSerializable(typeof(UsageItem[]))]
[JsonSerializable(typeof(UsageBatchRequest))]
[JsonSerializable(typeof(ClientLoginRequest))]
[JsonSerializable(typeof(ClientLoginResponse))]
[JsonSerializable(typeof(ClientRosterRequest))]
[JsonSerializable(typeof(ClientRosterResponse))]
[JsonSerializable(typeof(PeerAddressDto))]
[JsonSerializable(typeof(PeerAddressDto[]))]
[JsonSerializable(typeof(PeerServiceDto))]
[JsonSerializable(typeof(PeerServiceDto[]))]
[JsonSerializable(typeof(PeerReachDto))]
[JsonSerializable(typeof(PeerReachDto[]))]
public partial class ContractJsonContext : JsonSerializerContext
{
}
