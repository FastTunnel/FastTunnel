// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FastTunnel.Control.Migrations.Postgres
{
    /// <summary>两步验证不再提供：移除账号表遗留的 TOTP 字段。</summary>
    public partial class DropTwoFactorFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "two_factor_enabled", table: "account");
            migrationBuilder.DropColumn(name: "authenticator_key", table: "account");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "two_factor_enabled",
                table: "account",
                type: "boolean",
                nullable: false,
                defaultValue: false);
            migrationBuilder.AddColumn<string>(
                name: "authenticator_key",
                table: "account",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);
        }
    }
}
