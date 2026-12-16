using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Banking.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReviewerWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RejectionReason",
                table: "documents",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "VerifiedBy",
                table: "documents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AssignedReviewerId",
                table: "applications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DecidedAt",
                table: "applications",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DecisionNote",
                table: "applications",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RejectionReasonCode",
                table: "applications",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "application_info_requests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    Message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    RequestedFields = table.Column<string[]>(type: "text[]", nullable: false),
                    RequestedDocumentTypes = table.Column<string[]>(type: "text[]", nullable: false),
                    DocumentBaselines = table.Column<string>(type: "jsonb", nullable: false),
                    CompletedFormFields = table.Column<string[]>(type: "text[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_application_info_requests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_application_info_requests_applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_application_info_requests_identity_users_RequestedBy",
                        column: x => x.RequestedBy,
                        principalTable: "identity_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_documents_VerifiedBy",
                table: "documents",
                column: "VerifiedBy");

            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON application_info_requests TO banking_runtime;");

            migrationBuilder.CreateIndex(
                name: "IX_applications_AssignedReviewerId",
                table: "applications",
                column: "AssignedReviewerId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_Status_AssignedReviewerId_SubmittedAt",
                table: "applications",
                columns: new[] { "Status", "AssignedReviewerId", "SubmittedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_application_info_requests_ApplicationId",
                table: "application_info_requests",
                column: "ApplicationId",
                unique: true,
                filter: "\"ResolvedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_application_info_requests_RequestedBy",
                table: "application_info_requests",
                column: "RequestedBy");

            migrationBuilder.AddForeignKey(
                name: "FK_applications_identity_users_AssignedReviewerId",
                table: "applications",
                column: "AssignedReviewerId",
                principalTable: "identity_users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_documents_identity_users_VerifiedBy",
                table: "documents",
                column: "VerifiedBy",
                principalTable: "identity_users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_applications_identity_users_AssignedReviewerId",
                table: "applications");

            migrationBuilder.DropForeignKey(
                name: "FK_documents_identity_users_VerifiedBy",
                table: "documents");

            migrationBuilder.DropTable(
                name: "application_info_requests");

            migrationBuilder.DropIndex(
                name: "IX_documents_VerifiedBy",
                table: "documents");

            migrationBuilder.DropIndex(
                name: "IX_applications_AssignedReviewerId",
                table: "applications");

            migrationBuilder.DropIndex(
                name: "IX_applications_Status_AssignedReviewerId_SubmittedAt",
                table: "applications");

            migrationBuilder.DropColumn(
                name: "RejectionReason",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "VerifiedBy",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "AssignedReviewerId",
                table: "applications");

            migrationBuilder.DropColumn(
                name: "DecidedAt",
                table: "applications");

            migrationBuilder.DropColumn(
                name: "DecisionNote",
                table: "applications");

            migrationBuilder.DropColumn(
                name: "RejectionReasonCode",
                table: "applications");
        }
    }
}
