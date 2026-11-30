using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FastTunnel.Control.Migrations.Postgres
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
                type: "integer",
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
