// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Collections.Generic;
using FastTunnel.Core.Config;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace FastTunnel.Core.Tests;

/// <summary>
/// 线上部署只往 Secret 里写 Api:JWT:IssuerSigningKey，其余 JWT 键靠配置类自带默认值。
/// </summary>
public class JwtConfigDefaultsTests
{
    [Fact]
    public void KeyOnlyConfig_KeepsUsableTokenLifetime()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["FastTunnel:Api:JWT:IssuerSigningKey"] = new string('k', 32),
        }).Build();

        var jwt = configuration.GetSection("FastTunnel").Get<DefaultServerConfig>().Api.JWT;

        // Expires=0 会让令牌的 exp 等于签发时间，表现为「登录成功但接口全回 invalid_token」
        Assert.True(jwt.Expires > 0, "缺省 Expires 必须给出正向有效期");
        Assert.True(jwt.ClockSkew >= 0);
    }

    [Fact]
    public void ExplicitConfig_OverridesDefaults()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["FastTunnel:Api:JWT:IssuerSigningKey"] = new string('k', 32),
            ["FastTunnel:Api:JWT:Expires"] = "30",
            ["FastTunnel:Api:JWT:ClockSkew"] = "3",
        }).Build();

        var jwt = configuration.GetSection("FastTunnel").Get<DefaultServerConfig>().Api.JWT;

        Assert.Equal(30, jwt.Expires);
        Assert.Equal(3, jwt.ClockSkew);
        Assert.Equal(new string('k', 32), jwt.IssuerSigningKey);
    }
}
