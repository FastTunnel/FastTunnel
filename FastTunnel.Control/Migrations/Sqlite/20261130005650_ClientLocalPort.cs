using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FastTunnel.Control.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class ClientLocalPort : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "client_local_port",
                table: "tenant",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "client_local_port",
                table: "tenant");
        }
    }
}
