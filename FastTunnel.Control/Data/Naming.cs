// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace FastTunnel.Control.Data;

/// <summary>
/// snake_case 命名约定。
///
/// Npgsql 提供同名扩展，但 SQLite 侧没有；两个提供方共用一份模型和一份手写 DDL，
/// 所以自己实现一套，保证「EF 期望的列名」与「建表脚本里的列名」在任何提供方下一致。
/// </summary>
internal static class NamingConvention
{
    public static ModelBuilder SnakeCase(this ModelBuilder model)
    {
        foreach (var entity in model.Model.GetEntityTypes())
        {
            entity.SetTableName(ToSnakeCase(entity.ClrType.Name));

            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.Name));
            }

            foreach (var index in entity.GetIndexes())
            {
                var columns = new List<string>();
                foreach (var property in index.Properties)
                {
                    columns.Add(property.GetColumnName());
                }

                index.SetDatabaseName($"ix_{entity.GetTableName()}_{string.Join("_", columns)}");
            }
        }

        return model;
    }

    /// <summary><c>OwnerAccountId</c> → <c>owner_account_id</c>，连续大写视作一个词（<c>ApiToken</c> → <c>api_token</c>）。</summary>
    internal static string ToSnakeCase(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return name;
        }

        var buffer = new System.Text.StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var current = name[i];
            if (!char.IsUpper(current))
            {
                buffer.Append(current);
                continue;
            }

            var previousIsLower = i > 0 && char.IsLower(name[i - 1]);
            var nextIsLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
            if (i > 0 && (previousIsLower || nextIsLower))
            {
                buffer.Append('_');
            }

            buffer.Append(char.ToLowerInvariant(current));
        }

        return buffer.ToString();
    }
}
