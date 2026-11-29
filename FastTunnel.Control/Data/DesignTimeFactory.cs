// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FastTunnel.Control.Data;

/// <summary>
/// 迁移生成期的上下文工厂。<c>dotnet ef migrations add --context SqliteControlDbContext</c>
/// 与 <c>--context PostgresControlDbContext</c> 分别生成两套迁移，这里只提供设计期连接串，
/// 不影响运行时（运行时由 Program 按配置注册具体上下文）。
/// </summary>
public sealed class DesignTimeDbContextFactory :
    IDesignTimeDbContextFactory<SqliteControlDbContext>,
    IDesignTimeDbContextFactory<PostgresControlDbContext>
{
    public SqliteControlDbContext CreateDbContext(string[] args)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "design-time", "fasttunnel-control.db");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var options = new DbContextOptionsBuilder<SqliteControlDbContext>()
            .UseSqlite($"Data Source={path};Foreign Keys=True")
            .Options;
        return new SqliteControlDbContext(options);
    }

    PostgresControlDbContext IDesignTimeDbContextFactory<PostgresControlDbContext>.CreateDbContext(string[] args)
    {
        // 生成迁移只需要服务器版本信息，不需要真的连库；这里刻意给一个不存在的端点，
        // 避免误把开发机数据库当成迁移目标。
        var options = new DbContextOptionsBuilder<PostgresControlDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=5432;Database=fasttunnel_control;Username=postgres;Password=design-time-only")
            .Options;
        return new PostgresControlDbContext(options);
    }
}
