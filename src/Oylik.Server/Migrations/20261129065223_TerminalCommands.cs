using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Oylik.Server.Migrations
{
    /// <inheritdoc />
    public partial class TerminalCommands : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Kind",
                table: "ApiKeys",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "EmployeeFaces",
                columns: table => new
                {
                    InstallationId = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Jpeg = table.Column<byte[]>(type: "bytea", nullable: false),
                    UpdatedAt = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmployeeFaces", x => new { x.InstallationId, x.EmployeeId });
                });

            migrationBuilder.CreateTable(
                name: "TerminalCommands",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    InstallationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<int>(type: "integer", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: true),
                    Payload = table.Column<byte[]>(type: "bytea", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<long>(type: "bigint", nullable: false),
                    StartedAt = table.Column<long>(type: "bigint", nullable: true),
                    FinishedAt = table.Column<long>(type: "bigint", nullable: true),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Result = table.Column<byte[]>(type: "bytea", nullable: true),
                    UpdatedAt = table.Column<long>(type: "bigint", nullable: false),
                    TargetAgentId = table.Column<Guid>(type: "uuid", nullable: true),
                    TakenByAgentId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TerminalCommands", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TerminalStatuses",
                columns: table => new
                {
                    InstallationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Json = table.Column<string>(type: "text", nullable: false),
                    ReportedAt = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TerminalStatuses", x => new { x.InstallationId, x.AgentId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_TerminalCommands_InstallationId_Status_CreatedAt",
                table: "TerminalCommands",
                columns: new[] { "InstallationId", "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_TerminalCommands_InstallationId_UpdatedAt",
                table: "TerminalCommands",
                columns: new[] { "InstallationId", "UpdatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmployeeFaces");

            migrationBuilder.DropTable(
                name: "TerminalCommands");

            migrationBuilder.DropTable(
                name: "TerminalStatuses");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "ApiKeys");
        }
    }
}
