using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Banking.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CaseReplies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "playbook_templates",
                columns: new[] { "Code", "Body", "Category", "Guard", "IsActive", "PairedAction", "Tone", "Version" },
                values: new object[,]
                {
                    { "K-LIMIT", "Hello {{customer_first_name}}, the upload limit has been reached for a required document. We can review the failed attempts through this ticket. If another upload is needed, we can guide you through withdrawing this application and starting a new one.", "KYC_DOCUMENTS", "DOCUMENT_LIMIT", true, null, "empathetic", "v1" },
                    { "K-PENDING", "Hello {{customer_first_name}}, your application is under review. Your current documents have passed the upload checks. Watch Updates for the decision or a new request from the reviewer.", "KYC_DOCUMENTS", "CLEAN_REVIEW", true, null, "concise", "v1" },
                    { "K-RETURN", "Hello {{customer_first_name}}, your current documents have passed the upload checks. Open the information request, complete any outstanding corrections and select Resubmit application to return it to the reviewer.", "KYC_DOCUMENTS", "RETURN_CORRECTIONS", true, null, "concise", "v1" },
                    { "K-REVIEW", "Hello {{customer_first_name}}, a document needs reviewer attention. Please check your application for a correction request before attempting another upload. We can refer the document to Operations through this ticket.", "KYC_DOCUMENTS", "DOCUMENT_REVIEW", true, null, "formal", "v1" }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "playbook_templates",
                keyColumn: "Code",
                keyValue: "K-LIMIT");

            migrationBuilder.DeleteData(
                table: "playbook_templates",
                keyColumn: "Code",
                keyValue: "K-PENDING");

            migrationBuilder.DeleteData(
                table: "playbook_templates",
                keyColumn: "Code",
                keyValue: "K-RETURN");

            migrationBuilder.DeleteData(
                table: "playbook_templates",
                keyColumn: "Code",
                keyValue: "K-REVIEW");
        }
    }
}
