// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using FastTunnel.Api.Models;
using FastTunnel.Core.Config;
using FastTunnel.Server.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;

namespace FastTunnel.Api.Controllers
{
    public class AccountController : BaseController
    {
        readonly IOptionsMonitor<DefaultServerConfig> serverOptionsMonitor;

        public AccountController(IOptionsMonitor<DefaultServerConfig> optionsMonitor)
        {
            serverOptionsMonitor = optionsMonitor;
        }

        /// <summary>
        /// 获取Token
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        [AllowAnonymous]
        [HttpPost]
        public ApiResponse GetToken(GetTokenRequest request)
        {
            if ((serverOptionsMonitor.CurrentValue?.Api?.Accounts?.Length ?? 0) == 0)
            {
                ApiResponse.code = ErrorCodeEnum.NoAccount;
                ApiResponse.message = "账号或密码错误";
                return ApiResponse;
            }

            var account = serverOptionsMonitor.CurrentValue.Api.Accounts.FirstOrDefault((x) =>
            {
                return x.Name.Equals(request.account) && x.Password.Equals(request.password);
            });

            if (account == null)
            {
                ApiResponse.code = ErrorCodeEnum.NoAccount;
                ApiResponse.message = "账号或密码错误";
                return ApiResponse;
            }

            // 生成Token
            var claims = new[] {
                    new Claim("Name", account.Name)
                };

            // HS256 要求密钥不短于 256 位。仓库示例值曾短到这里以下，结果是 GenerateToken
            // 抛 IDX10720，前端只看到一个没有正文的响应，很难定位——所以显式回成信封错误。
            var signingKey = serverOptionsMonitor.CurrentValue.Api.JWT.IssuerSigningKey;
            if (System.Text.Encoding.UTF8.GetByteCount(signingKey ?? string.Empty) < 32)
            {
                ApiResponse.code = ErrorCodeEnum.Exception;
                ApiResponse.message = "FastTunnel:Api:JWT:IssuerSigningKey 不足 32 字节，无法签发令牌，请在服务端配置里换成至少 32 字节的随机串";
                return ApiResponse;
            }

            ApiResponse.data = "Bearer " + GenerateToken(
                claims,
                signingKey ?? string.Empty,
                serverOptionsMonitor.CurrentValue.Api.JWT.Expires,
                serverOptionsMonitor.CurrentValue.Api.JWT.ValidIssuer,
                serverOptionsMonitor.CurrentValue.Api.JWT.ValidAudience);

            return ApiResponse;
        }

        public static string GenerateToken(
            IEnumerable<Claim> claims, string Secret, int expiresMinutes = 60, string issuer = null, string audience = null)
        {
            var key = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(Secret));
            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            var securityToken = new JwtSecurityToken(
                issuer: issuer,
                audience: audience,
                claims: claims,
                expires: DateTime.Now.AddMinutes(expiresMinutes),
                signingCredentials: creds);

            return new JwtSecurityTokenHandler().WriteToken(securityToken);
        }
    }
}
