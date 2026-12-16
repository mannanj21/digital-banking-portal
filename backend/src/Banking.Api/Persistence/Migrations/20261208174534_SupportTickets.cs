using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Banking.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SupportTickets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tickets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: true),
                    AssignedAgentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReferenceNo = table.Column<string>(type: "character varying(28)", maxLength: 28, nullable: false),
                    Subject = table.Column<string>(type: "character varying(140)", maxLength: 140, nullable: false),
                    Category = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: false),
                    EscalationLevel = table.Column<int>(type: "integer", nullable: false),
                    ReopenedCount = table.Column<int>(type: "integer", nullable: false),
                    RowVersion = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tickets", x => x.Id);
                    table.CheckConstraint("CK_tickets_escalation", "\"EscalationLevel\" BETWEEN 0 AND 1");
                    table.CheckConstraint("CK_tickets_priority", "\"Priority\" BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_tickets_applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tickets_identity_users_AssignedAgentId",
                        column: x => x.AssignedAgentId,
                        principalTable: "identity_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tickets_identity_users_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "identity_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ticket_escalations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: true),
                    RaisedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReasonCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ticket_escalations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ticket_escalations_applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ticket_escalations_identity_users_RaisedBy",
                        column: x => x.RaisedBy,
                        principalTable: "identity_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ticket_escalations_identity_users_ResolvedBy",
                        column: x => x.ResolvedBy,
                        principalTable: "identity_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ticket_escalations_tickets_TicketId",
                        column: x => x.TicketId,
                        principalTable: "tickets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ticket_messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    SenderId = table.Column<Guid>(type: "uuid", nullable: false),
                    SenderRole = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    IsInternalNote = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ticket_messages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ticket_messages_identity_users_SenderId",
                        column: x => x.SenderId,
                        principalTable: "identity_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ticket_messages_tickets_TicketId",
                        column: x => x.TicketId,
                        principalTable: "tickets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ticket_sla_cycles",
                columns: table => new
                {
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    CycleNo = table.Column<int>(type: "integer", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PausedDuration = table.Column<TimeSpan>(type: "interval", nullable: false),
                    PausedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FirstResponseDueAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolutionDueAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FirstRespondedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FirstBreachedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolutionBreachedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FirstRiskSent = table.Column<bool>(type: "boolean", nullable: false),
                    ResolutionRiskSent = table.Column<bool>(type: "boolean", nullable: false),
                    FirstBreachSent = table.Column<bool>(type: "boolean", nullable: false),
                    ResolutionBreachSent = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ticket_sla_cycles", x => new { x.TicketId, x.CycleNo });
                    table.ForeignKey(
                        name: "FK_ticket_sla_cycles_tickets_TicketId",
                        column: x => x.TicketId,
                        principalTable: "tickets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ticket_status_history",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                    Action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    FromStatus = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    ToStatus = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ticket_status_history", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ticket_status_history_tickets_TicketId",
                        column: x => x.TicketId,
                        principalTable: "tickets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ticket_escalations_ApplicationId_ReasonCode",
                table: "ticket_escalations",
                columns: new[] { "ApplicationId", "ReasonCode" },
                unique: true,
                filter: "\"Kind\" = 'REVIEWER' AND \"ResolvedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ticket_escalations_ApplicationId_ResolvedAt",
                table: "ticket_escalations",
                columns: new[] { "ApplicationId", "ResolvedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ticket_escalations_RaisedBy",
                table: "ticket_escalations",
                column: "RaisedBy");

            migrationBuilder.CreateIndex(
                name: "IX_ticket_escalations_ResolvedBy",
                table: "ticket_escalations",
                column: "ResolvedBy");

            migrationBuilder.CreateIndex(
                name: "IX_ticket_escalations_TicketId_Kind_ReasonCode",
                table: "ticket_escalations",
                columns: new[] { "TicketId", "Kind", "ReasonCode" },
                unique: true,
                filter: "\"ResolvedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ticket_messages_SenderId",
                table: "ticket_messages",
                column: "SenderId");

            migrationBuilder.CreateIndex(
                name: "IX_ticket_messages_TicketId_CreatedAt_Id",
                table: "ticket_messages",
                columns: new[] { "TicketId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ticket_sla_cycles_EndedAt_FirstResponseDueAt_ResolutionDueAt",
                table: "ticket_sla_cycles",
                columns: new[] { "EndedAt", "FirstResponseDueAt", "ResolutionDueAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ticket_status_history_TicketId_CreatedAt",
                table: "ticket_status_history",
                columns: new[] { "TicketId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_tickets_ApplicationId",
                table: "tickets",
                column: "ApplicationId");

            migrationBuilder.CreateIndex(
                name: "IX_tickets_AssignedAgentId_Status_Priority",
                table: "tickets",
                columns: new[] { "AssignedAgentId", "Status", "Priority" });

            migrationBuilder.CreateIndex(
                name: "IX_tickets_CustomerId_ApplicationId_CreatedAt",
                table: "tickets",
                columns: new[] { "CustomerId", "ApplicationId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_tickets_CustomerId_Status_CreatedAt",
                table: "tickets",
                columns: new[] { "CustomerId", "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_tickets_ReferenceNo",
                table: "tickets",
                column: "ReferenceNo",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_tickets_Status_ResolvedAt",
                table: "tickets",
                columns: new[] { "Status", "ResolvedAt" });

            migrationBuilder.Sql("""
                GRANT SELECT, INSERT, UPDATE ON tickets, ticket_sla_cycles, ticket_escalations TO banking_runtime;
                GRANT SELECT, INSERT ON ticket_messages, ticket_status_history TO banking_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ticket_escalations");

            migrationBuilder.DropTable(
                name: "ticket_messages");

            migrationBuilder.DropTable(
                name: "ticket_sla_cycles");

            migrationBuilder.DropTable(
                name: "ticket_status_history");

            migrationBuilder.DropTable(
                name: "tickets");
        }
    }
}
