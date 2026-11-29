// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;
using System.Threading;
using System.Threading.Tasks;
using FastTunnel.Control.Data;
using FastTunnel.Control.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FastTunnel.Control.Shared.Application;

/// <summary>
/// 唯一约束冲突的翻译。「先查后插」在并发下总有窗口，最终裁决落在数据库；
/// 冲突必须翻成 409 的业务文案，而不是让原始异常穿成 500 —— 规范第 7 节要求并发冲突可判定。
/// </summary>
public static class DbConflicts
{
    public static async Task SaveAsync(ControlDbContext db, CancellationToken token, Func<ControlException> onUnique)
    {
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error))
        {
            throw onUnique();
        }
    }

    public static bool IsUniqueViolation(DbUpdateException error) => error.InnerException switch
    {
        // SQLITE_CONSTRAINT：唯一索引与外键共用这一码，本层只用在带唯一索引的写入上。
        SqliteException sqlite => sqlite.SqliteErrorCode == 19,
        PostgresException postgres => postgres.SqlState == PostgresErrorCodes.UniqueViolation,
        _ => false,
    };
}
