using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Banking.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SubmissionGuidance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "playbook_templates",
                columns: new[] { "Code", "Body", "Category", "Guard", "IsActive", "PairedAction", "Tone", "Version" },
                values: new object[,]
                {
                    { "A-BLOCKED", "Hello, your {{product_name}} application is still a draft. Before submitting it, complete these steps. {{submission_blockers_label}} Then return to the application and select Submit application.", "GENERAL", "DRAFT_BLOCKED", true, "SEND_STATUS_UPDATE", "concise", "v1" },
                    { "A-CORRECT", "Hello, your {{product_name}} application has an open information request. Before resubmitting, complete these steps. {{submission_blockers_label}} Confirm the requested profile fields when prompted and select Resubmit application.", "GENERAL", "CORRECTIONS_BLOCKED", true, "SEND_STATUS_UPDATE", "concise", "v1" },
                    { "A-INACTIVE", "Hello, this {{product_name}} application is marked {{application_status_label}} and cannot be submitted or edited. You can start a new application from Products. The previous application remains in your history.", "GENERAL", "APPLICATION_INACTIVE", true, "SEND_STATUS_UPDATE", "concise", "v1" },
                    { "A-LINK", "Hello, please confirm which application you need help with. We can link it to this ticket and check its current requirements before giving application-specific instructions.", "GENERAL", "APPLICATION_UNLINKED", true, null, "concise", "v1" },
                    { "A-READY", "Hello, the submission checks for your {{product_name}} draft are complete. Open the application and select Submit application to send it for review. The reviewer makes the application decision after submission.", "GENERAL", "DRAFT_READY", true, "SEND_STATUS_UPDATE", "concise", "v1" }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "playbook_templates",
                keyColumn: "Code",
                keyValue: "A-BLOCKED");

            migrationBuilder.DeleteData(
                table: "playbook_templates",
                keyColumn: "Code",
                keyValue: "A-CORRECT");

            migrationBuilder.DeleteData(
                table: "playbook_templates",
                keyColumn: "Code",
                keyValue: "A-INACTIVE");

            migrationBuilder.DeleteData(
                table: "playbook_templates",
                keyColumn: "Code",
                keyValue: "A-LINK");

            migrationBuilder.DeleteData(
                table: "playbook_templates",
                keyColumn: "Code",
                keyValue: "A-READY");
        }
    }
}
