// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.IO;
using System.Linq;
using FastTunnel.Control.Data;
using FastTunnel.Control.Hosting;
using FastTunnel.Control.Modules;
using FastTunnel.Control.Modules.Identity.Domain;
using FastTunnel.Control.Modules.Identity.Infrastructure;
using FastTunnel.Control.Shared;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using System.Data.Common;
using Microsoft.AspNetCore.Identity;

var builder = WebApplication.CreateBuilder(args);

// 配置来源：appsettings + 环境变量 + 命令行。生产部署的密钥只从环境或机密配置进来，不落文件。
var options = new ControlOptions();
builder.Configuration.Bind(options);
if (string.IsNullOrWhiteSpace(options.Identity.IssuerSigningKey) && builder.Environment.IsDevelopment())
{
    // 开发环境免配置起步：密钥落在持久卷里，和生产同一份口径（重启后已签发的令牌仍可用），
    // 但绝不写进 appsettings.Development.json，否则仓库里就躺着一把能签发租户令牌的钥匙。
    options.Identity.IssuerSigningKey = DevelopmentKey.Load(StartupGuards.StorageDirectory(options));
}
StartupGuards.EnsureConfigured(options);
StartupGuards.EnsureSqliteDirectory(options);
builder.Services.AddSingleton(options);

builder.Host.UseSerilog((ctx, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("component", "control"));

// 双提供方共用一份模型配置；迁移集各自独立，所以上下文类也各自独立。
var connectionString = StartupGuards.BuildConnectionString(options);
var migrationsAssembly = typeof(ControlDbContext).Assembly.GetName().Name!;
if (options.Database.Provider == DatabaseProvider.PostgreSql)
{
    builder.Services.AddDbContext<PostgresControlDbContext>(o => o.UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(migrationsAssembly)));
    builder.Services.AddScoped<ControlDbContext>(sp => sp.GetRequiredService<PostgresControlDbContext>());
}
else
{
    builder.Services.AddDbContext<SqliteControlDbContext>(o => o
        .UseSqlite(connectionString, sqlite => sqlite.MigrationsAssembly(migrationsAssembly))
        .AddInterceptors(new SqliteBusyInterceptor(options.Database.BusyTimeoutMs)));
    builder.Services.AddScoped<ControlDbContext>(sp => sp.GetRequiredService<SqliteControlDbContext>());
}

// 身份栈：密码哈希、锁定、TOTP、邮箱验证与重置流程全部走 ASP.NET Core Identity。
// 领域实体保持 POCO，由自定义 store 落到控制面自己的表上，避免领域层依赖 Identity 类型。
// 邮箱规范化用控制面自己的规则（小写 + 去别名），必须在 AddIdentityCore 之前替换默认 normalizer，
// 否则 Identity 写入的 UpperInvariant 会让注册查重与登录查号走两套键。
builder.Services.AddScoped<ILookupNormalizer, EmailLookupNormalizer>();
builder.Services.AddScoped<IUserStore<Account>, AccountStore>();
builder.Services.AddIdentityCore<Account>(identity =>
{
    identity.User.RequireUniqueEmail = true;
    identity.Password.RequiredLength = options.Identity.MinPasswordLength;
    identity.Password.RequireNonAlphanumeric = false;
    identity.Password.RequireUppercase = true;
    identity.Password.RequireLowercase = true;
    identity.Password.RequireDigit = true;
    identity.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(options.Identity.LockoutMinutes);
    identity.Lockout.MaxFailedAccessAttempts = options.Identity.MaxFailedLogins;
    identity.Lockout.AllowedForNewUsers = true;
}).AddDefaultTokenProviders();

// 验证链接与重置链接依赖 DataProtection 密钥环：不落持久卷的话，重启会让所有已发出的链接失效。
var keyRing = Path.Combine(StartupGuards.StorageDirectory(options), "keys");
Directory.CreateDirectory(keyRing);
builder.Services.AddDataProtection()
    .SetApplicationName("fasttunnel-control")
    .PersistKeysToFileSystem(new DirectoryInfo(keyRing));

builder.Services.AddFastTunnelAuth(options);
builder.Services.AddFastTunnelRateLimiters(options);
builder.Services.AddControlHealth(options);
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddControlModules();
builder.Services.AddControlBackgroundJobs();

builder.Services.AddControllers().AddJsonOptions(json =>
{
    // 与 FastTunnel.Contracts.ContractJson 同一口径（camelCase），控制台与节点客户端只用一套字段写法；
    // 时间统一带 UTC 标识，否则浏览器按本地时区解析会整站偏差一个时区。
    JsonTypeOptions.Configure(json.JsonSerializerOptions);
});

var consoleOrigin = "https://" + options.Gateway.ConsoleDomain;
var opsOrigin = options.Gateway.OpsDomain is null ? consoleOrigin : "https://" + options.Gateway.OpsDomain;
builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy => policy
    .WithOrigins(consoleOrigin, opsOrigin)
    .AllowCredentials()
    .AllowAnyHeader()
    .AllowAnyMethod()));

var app = builder.Build();

// 启动期 fail-fast：连不上库或迁移落后于程序，宁可不起服务，也不要半残状态对外发号。
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
    // 用真实开连接代替 CanConnect：后者把失败原因吞成布尔值，部署时只能看到「连不上」而看不到为什么。
    try
    {
        await db.Database.OpenConnectionAsync();
        await db.Database.CloseConnectionAsync();
    }
    catch (Exception error)
    {
        var target = options.Database.Provider == DatabaseProvider.Sqlite
            ? StartupGuards.ResolveSqlitePath(options.Database.SqliteDataSource)
            : "(见 ConnectionStrings:Control，不回显连接串)";
        throw new InvalidOperationException($"无法连接控制面数据库（{options.Database.Provider} → {target}），拒绝启动：{error.Message}", error);
    }

    if (options.Database.MigrateOnStartup)
    {
        await db.Database.MigrateAsync();
    }
    else
    {
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
        if (pending.Length > 0)
        {
            throw new InvalidOperationException(
                $"数据库迁移落后（{string.Join(",", pending)}）。生产升级请执行 dotnet ef database update，"
                + "或显式打开 Database:MigrateOnStartup");
        }
    }

    await StartupSeed.ApplyAsync(db, options);
}

app.UseSerilogRequestLogging(cfg => cfg.EnrichDiagnosticContext = (diag, http) =>
{
    diag.Set("request_id", TraceIds.Current(http));
    // 凭据永不进日志：只记录「带了没有」，不记录内容。查询串里的 token 参数由路由层拒绝。
    diag.Set("has_authorization", http.Request.Headers.ContainsKey("Authorization"));
});

app.Use(async (http, next) =>
{
    TraceIds.Attach(http);
    await next();
});
app.UseMiddleware<ProblemDetailsMiddleware>();
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseCsrfGuard();
app.UseAuthorization();
app.MapControllers();
app.MapControlHealth();

Log.Information("FastTunnel Control 启动完成 provider={Provider} console={Console} edge={Edge}",
    options.Database.Provider, options.Gateway.ConsoleDomain, options.Gateway.EdgeDomain);

app.Run();

/// <summary>
/// SQLite 打开连接时设置 busy_timeout。默认立即返回 SQLITE_BUSY，在双租户并发写入的隔离测试里
/// 会伪装成业务冲突；设置忙等窗口之后，真正的冲突仍然是唯一约束与并发令牌失败。
/// </summary>
internal sealed class SqliteBusyInterceptor(int busyTimeoutMs) : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Pragma(connection);

    public override System.Threading.Tasks.Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, System.Threading.CancellationToken cancellationToken = default)
    {
        Pragma(connection);
        return System.Threading.Tasks.Task.CompletedTask;
    }

    private void Pragma(DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA busy_timeout={busyTimeoutMs};";
        command.ExecuteNonQuery();
    }
}
