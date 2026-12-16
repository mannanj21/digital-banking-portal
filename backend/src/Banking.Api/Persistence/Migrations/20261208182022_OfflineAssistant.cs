using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Banking.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OfflineAssistant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_analyses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketVersion = table.Column<long>(type: "bigint", nullable: false),
                    ContextKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ModelId = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    PromptVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    PlaybookVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Output = table.Column<string>(type: "jsonb", nullable: true),
                    RuleCodes = table.Column<string[]>(type: "text[]", nullable: false),
                    InputTokens = table.Column<int>(type: "integer", nullable: true),
                    OutputTokens = table.Column<int>(type: "integer", nullable: true),
                    LatencyMs = table.Column<long>(type: "bigint", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_analyses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ai_analyses_identity_users_RequestedBy",
                        column: x => x.RequestedBy,
                        principalTable: "identity_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ai_analyses_tickets_TicketId",
                        column: x => x.TicketId,
                        principalTable: "tickets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "playbook_policies",
                columns: table => new
                {
                    Code = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Rule = table.Column<string>(type: "text", nullable: false),
                    Version = table.Column<string>(type: "text", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_playbook_policies", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "playbook_templates",
                columns: table => new
                {
                    Code = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Category = table.Column<string>(type: "text", nullable: false),
                    Tone = table.Column<string>(type: "text", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    Guard = table.Column<string>(type: "text", nullable: false),
                    PairedAction = table.Column<string>(type: "text", nullable: true),
                    Version = table.Column<string>(type: "text", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_playbook_templates", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "ai_feedback",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AnalysisId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemType = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    ItemIndex = table.Column<int>(type: "integer", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_feedback", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ai_feedback_ai_analyses_AnalysisId",
                        column: x => x.AnalysisId,
                        principalTable: "ai_analyses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ai_feedback_identity_users_AgentId",
                        column: x => x.AgentId,
                        principalTable: "identity_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "playbook_policies",
                columns: new[] { "Code", "IsActive", "Rule", "Version" },
                values: new object[,]
                {
                    { "P-01", true, "Never guarantee an application's approval or rejection outcome.", "v1" },
                    { "P-02", true, "State only configured service targets. Never invent deadlines or exact completion dates.", "v1" },
                    { "P-03", true, "Never expose full PAN, Aadhaar, account numbers, credentials or internal notes.", "v1" },
                    { "P-04", true, "Never request passwords, OTPs, PINs or full card details.", "v1" },
                    { "P-05", true, "Explain rejection only using approved customer-facing reason labels.", "v1" },
                    { "P-06", true, "Fraud and security tickets require senior-agent handling.", "v1" },
                    { "P-07", true, "Acknowledge complaints professionally and follow configured escalation rules.", "v1" },
                    { "P-08", true, "Provide supported product facts only. Do not give investment or borrowing recommendations.", "v1" },
                    { "P-09", true, "Never recommend or claim an unavailable system action.", "v1" },
                    { "P-10", true, "Never disclose another customer's information.", "v1" },
                    { "P-11", true, "Every customer-facing reply requires human confirmation.", "v1" },
                    { "P-12", true, "Request uploads only through permitted application workflows.", "v1" },
                    { "P-13", true, "Use only the approved portal link.", "v1" },
                    { "P-14", true, "Use controlled synthetic context with mandatory redaction.", "v1" }
                });

            migrationBuilder.InsertData(
                table: "playbook_templates",
                columns: new[] { "Code", "Body", "Category", "Guard", "IsActive", "PairedAction", "Tone", "Version" },
                values: new object[,]
                {
                    { "T-01", "Hello {{customer_first_name}}, thank you for contacting us. We understand your concern and are reviewing your request. We will provide an update through this support ticket once further information is available.", "GENERAL", "GREETING", true, null, "empathetic", "v1" },
                    { "T-02", "Hello {{customer_first_name}}, your {{product_name}} application ({{application_ref}}) is currently under review. You can track its progress through your application dashboard. We will notify you when its status changes.", "APPLICATION_STATUS", "UNDER_REVIEW", true, "SEND_STATUS_UPDATE", "concise", "v1" },
                    { "T-03", "Hello {{customer_first_name}}, additional information is required to continue reviewing your application {{application_ref}}. Please open your application dashboard and complete the outstanding information request before resubmitting.", "APPLICATION_STATUS", "INFO", true, "SEND_STATUS_UPDATE", "formal", "v1" },
                    { "T-04", "Hello {{customer_first_name}}, we were unable to verify your submitted {{document_type_label}}. Please upload a suitable replacement through your application dashboard and resubmit the requested information.", "KYC_DOCUMENTS", "REJECTED_DOCUMENT", true, "REQUEST_DOC_RESUBMISSION", "concise", "v1" },
                    { "T-05", "Hello {{customer_first_name}}, your uploaded {{document_type_label}} could not be accepted by our document checks. Please upload a valid replacement in PDF, JPEG or PNG format within the permitted file size.", "KYC_DOCUMENTS", "BLOCKED_DOCUMENT", true, "REQUEST_DOC_RESUBMISSION", "formal", "v1" },
                    { "T-06", "Hello {{customer_first_name}}, we apologize for the delay in reviewing your application {{application_ref}}. We understand the inconvenience this may cause. We are checking the current status and will share an update when further information is available.", "APPLICATION_STATUS", "OVERDUE", true, "ESCALATE_TO_REVIEWER", "empathetic", "v1" },
                    { "T-07", "Hello {{customer_first_name}}, unfortunately, your {{product_name}} application was not approved. {{rejection_reason_label}} You can review the decision through your application dashboard. Please contact us if you require further clarification.", "APPLICATION_STATUS", "REJECTED", true, "SEND_STATUS_UPDATE", "empathetic", "v1" },
                    { "T-08", "Hello {{customer_first_name}}, you can find the available banking products, eligibility requirements and required documents in our product catalogue. Please visit {{portal_link}} to explore these details.", "PRODUCT_QUERY", "CATALOGUE", true, null, "concise", "v1" },
                    { "T-09", "Hello {{customer_first_name}}, your concern has been referred to the appropriate team for further review. We will provide an update through this support ticket when additional information becomes available.", "GENERAL", "ESCALATED", true, null, "formal", "v1" },
                    { "T-10", "Hello {{customer_first_name}}, we take your security concern seriously. Your request requires specialist review. Please do not share passwords, OTPs, PINs or full card details in this ticket.", "FRAUD_SECURITY", "FRAUD", true, "ESCALATE_TO_SENIOR_AGENT", "empathetic", "v1" },
                    { "T-11", "Hello {{customer_first_name}}, could you please provide a brief description of the issue you are experiencing, including any non-sensitive error message? Please do not include confidential banking information or login credentials.", "GENERAL", "CLARIFY", true, null, "concise", "v1" },
                    { "T-12", "Hello {{customer_first_name}}, your support request has been marked as resolved. If you experience another issue or require further assistance, please contact our support team through the portal.", "GENERAL", "RESOLVED", true, "CLOSE_TICKET", "formal", "v1" },
                    { "T-STATUS", "Hello {{customer_first_name}}, your application {{application_ref}} is currently marked {{application_status_label}}. You can view the current details through your application dashboard.", "GENERAL", "GENERIC_STATUS", true, "SEND_STATUS_UPDATE", "concise", "v1" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_ai_analyses_RequestedBy_CreatedAt",
                table: "ai_analyses",
                columns: new[] { "RequestedBy", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_analyses_TicketId",
                table: "ai_analyses",
                column: "TicketId",
                unique: true,
                filter: "\"Status\" = 'RUNNING'");

            migrationBuilder.CreateIndex(
                name: "IX_ai_analyses_TicketId_CreatedAt",
                table: "ai_analyses",
                columns: new[] { "TicketId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_feedback_AgentId",
                table: "ai_feedback",
                column: "AgentId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_feedback_AnalysisId_AgentId_ItemType_ItemIndex",
                table: "ai_feedback",
                columns: new[] { "AnalysisId", "AgentId", "ItemType", "ItemIndex" },
                unique: true);

            migrationBuilder.Sql("""
                GRANT SELECT ON playbook_templates, playbook_policies TO banking_runtime;
                GRANT SELECT, INSERT, UPDATE ON ai_analyses TO banking_runtime;
                GRANT SELECT, INSERT ON ai_feedback TO banking_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_feedback");

            migrationBuilder.DropTable(
                name: "playbook_policies");

            migrationBuilder.DropTable(
                name: "playbook_templates");

            migrationBuilder.DropTable(
                name: "ai_analyses");
        }
    }
}
