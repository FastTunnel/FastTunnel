// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.IO;

namespace FastTunnel.Control.Hosting;

/// <summary>
/// 仅开发环境使用的签名密钥容器。放在持久卷而不是 appsettings.Development.json 里，
/// 是为了让「仓库中出现可用凭据」这件事不可能发生；生产环境读不到环境变量即拒绝启动。
/// </summary>
internal static class DevelopmentKey
{
    public static string Load(string storageDirectory)
    {
        var path = Path.Combine(storageDirectory, "issuer-signing.key");
        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path).Trim();
            if (existing.Length >= 32)
            {
                return existing;
            }
        }

        var secret = FastTunnel.Control.Shared.Ids.Secret();
        Directory.CreateDirectory(storageDirectory);
        File.WriteAllText(path, secret);
        Console.Error.WriteLine($"[development] 已生成签名密钥 {path}；该文件等同凭据，勿提交、勿复用至生产。");
        return secret;
    }
}
