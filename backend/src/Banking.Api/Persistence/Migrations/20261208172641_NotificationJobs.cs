using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Banking.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NotificationJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_applications_Status_ExpiresAt",
                table: "applications",
                columns: new[] { "Status", "ExpiresAt" });

            migrationBuilder.Sql("""
                GRANT UPDATE ("IsRead") ON TABLE public.notifications TO banking_runtime;
                CREATE FUNCTION public.clean_processed_outbox() RETURNS void
                LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog
                AS $cleanup$
                    DELETE FROM public.outbox_events
                    WHERE "Status" = 'PROCESSED' AND "ProcessedAt" < CURRENT_TIMESTAMP - INTERVAL '30 days';
                $cleanup$;
                REVOKE ALL ON FUNCTION public.clean_processed_outbox() FROM PUBLIC;
                GRANT EXECUTE ON FUNCTION public.clean_processed_outbox() TO banking_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION public.clean_processed_outbox();");
            migrationBuilder.Sql("""REVOKE UPDATE ("IsRead") ON TABLE public.notifications FROM banking_runtime;""");
            migrationBuilder.DropIndex(
                name: "IX_applications_Status_ExpiresAt",
                table: "applications");
        }
    }
}
