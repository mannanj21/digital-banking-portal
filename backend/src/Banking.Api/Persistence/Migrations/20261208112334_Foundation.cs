using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Banking.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Foundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "application_reference_number");

            migrationBuilder.CreateSequence(
                name: "ticket_reference_number");

            migrationBuilder.Sql("""
                GRANT SELECT ON TABLE public."__EFMigrationsHistory" TO banking_runtime;
                GRANT USAGE ON SEQUENCE public.application_reference_number, public.ticket_reference_number TO banking_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                REVOKE SELECT ON TABLE public."__EFMigrationsHistory" FROM banking_runtime;
                """);

            migrationBuilder.DropSequence(
                name: "application_reference_number");

            migrationBuilder.DropSequence(
                name: "ticket_reference_number");
        }
    }
}
