using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Banking.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OpenRouterQuota : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "openrouter_attempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    BlockedUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_openrouter_attempts", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_openrouter_attempts_CreatedAt",
                table: "openrouter_attempts",
                column: "CreatedAt");

            migrationBuilder.Sql("""
                GRANT SELECT, INSERT ON openrouter_attempts TO banking_runtime;
                GRANT UPDATE ("BlockedUntil") ON openrouter_attempts TO banking_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "openrouter_attempts");
        }
    }
}
