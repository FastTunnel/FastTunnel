// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using FastTunnel.Core.Config;
using FastTunnel.Core.Configuration;

namespace FastTunnel.Core.Protocol;

/// <summary>
/// 接入闸门覆盖层（<c>config/appsettings.override.json</c>）的 NativeAOT 序列化元数据。
///
/// 键名保持 PascalCase：这个文件最终由 Microsoft.Extensions.Configuration.Json 读取并绑定到
/// DefaultServerConfig，段名必须与配置属性对得上（配置绑定忽略大小写）。
/// WhenWritingNull 是语义要求——AccessGatePatch 里 null 表示「这项不改」，把 null 写进文件
/// 会让覆盖层凭空多出未设置的键。
/// </summary>
[JsonSourceGenerationOptions(
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true)]
[JsonSerializable(typeof(AccessOverrideFile))]
[JsonSerializable(typeof(AccessGatePatch))]
[JsonSerializable(typeof(AllowPortOptions))]
[JsonSerializable(typeof(List<AllowPortOptions>))]
[JsonSerializable(typeof(string[]))]
internal partial class AccessJsonContext : JsonSerializerContext
{
}
