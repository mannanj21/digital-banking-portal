using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Identity;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Tickets;

internal sealed class SupportTicket
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public Guid? ApplicationId { get; set; }
    public Guid? AssignedAgentId { get; set; }
    public required string ReferenceNo { get; set; }
    public required string Subject { get; set; }
    public required string Category { get; set; }
    public string Status { get; set; } = TicketRules.Open;
    public int Priority { get; set; }
    public int EscalationLevel { get; set; }
    public int ReopenedCount { get; set; }
    public long RowVersion { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
}

internal sealed class TicketMessage
{
    public Guid Id { get; set; }
    public Guid TicketId { get; set; }
    public Guid SenderId { get; set; }
    public required string SenderRole { get; set; }
    public required string Body { get; set; }
    public bool IsInternalNote { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class TicketSlaCycle
{
    public Guid TicketId { get; set; }
    public int CycleNo { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public TimeSpan PausedDuration { get; set; }
    public DateTimeOffset? PausedAt { get; set; }
    public DateTimeOffset FirstResponseDueAt { get; set; }
    public DateTimeOffset ResolutionDueAt { get; set; }
    public DateTimeOffset? FirstRespondedAt { get; set; }
    public DateTimeOffset? FirstBreachedAt { get; set; }
    public DateTimeOffset? ResolutionBreachedAt { get; set; }
    public bool FirstRiskSent { get; set; }
    public bool ResolutionRiskSent { get; set; }
    public bool FirstBreachSent { get; set; }
    public bool ResolutionBreachSent { get; set; }
}

internal sealed class TicketTransition
{
    public Guid Id { get; set; }
    public Guid TicketId { get; set; }
    public Guid? ActorId { get; set; }
    public required string Action { get; set; }
    public string? FromStatus { get; set; }
    public required string ToStatus { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class TicketEscalation
{
    public Guid Id { get; set; }
    public Guid TicketId { get; set; }
    public Guid? ApplicationId { get; set; }
    public Guid? RaisedBy { get; set; }
    public required string Kind { get; set; }
    public required string ReasonCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? ResolvedBy { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

internal static class TicketSchema
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<SupportTicket>(entity =>
        {
            entity.ToTable("tickets", table =>
            {
                table.HasCheckConstraint("CK_tickets_priority", "\"Priority\" BETWEEN 0 AND 3");
                table.HasCheckConstraint("CK_tickets_escalation", "\"EscalationLevel\" BETWEEN 0 AND 1");
            });
            entity.Property(row => row.ReferenceNo).HasMaxLength(28);
            entity.Property(row => row.Subject).HasMaxLength(140);
            entity.Property(row => row.Status).HasMaxLength(24);
            entity.Property(row => row.Category).HasMaxLength(24);
            entity.HasIndex(row => row.ReferenceNo).IsUnique();
            entity.HasIndex(row => new { row.CustomerId, row.Status, row.CreatedAt });
            entity.HasIndex(row => new { row.CustomerId, row.ApplicationId, row.CreatedAt });
            entity.HasIndex(row => new { row.AssignedAgentId, row.Status, row.Priority });
            entity.HasIndex(row => new { row.Status, row.ResolvedAt });
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(row => row.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(row => row.AssignedAgentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<BankingApplication>().WithMany().HasForeignKey(row => row.ApplicationId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<TicketMessage>(entity =>
        {
            entity.ToTable("ticket_messages");
            entity.Property(row => row.Body).HasMaxLength(4000);
            entity.Property(row => row.SenderRole).HasMaxLength(20);
            entity.HasIndex(row => new { row.TicketId, row.CreatedAt, row.Id });
            entity.HasOne<SupportTicket>().WithMany().HasForeignKey(row => row.TicketId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(row => row.SenderId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<TicketSlaCycle>(entity =>
        {
            entity.ToTable("ticket_sla_cycles").HasKey(row => new { row.TicketId, row.CycleNo });
            entity.HasIndex(row => new { row.EndedAt, row.FirstResponseDueAt, row.ResolutionDueAt });
            entity.HasOne<SupportTicket>().WithMany().HasForeignKey(row => row.TicketId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<TicketTransition>(entity =>
        {
            entity.ToTable("ticket_status_history");
            entity.Property(row => row.Action).HasMaxLength(40);
            entity.Property(row => row.FromStatus).HasMaxLength(24);
            entity.Property(row => row.ToStatus).HasMaxLength(24);
            entity.HasIndex(row => new { row.TicketId, row.CreatedAt });
            entity.HasOne<SupportTicket>().WithMany().HasForeignKey(row => row.TicketId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<TicketEscalation>(entity =>
        {
            entity.ToTable("ticket_escalations");
            entity.Property(row => row.Kind).HasMaxLength(20);
            entity.Property(row => row.ReasonCode).HasMaxLength(32);
            entity.HasIndex(row => new { row.TicketId, row.Kind, row.ReasonCode }).IsUnique()
                .HasFilter("\"ResolvedAt\" IS NULL");
            entity.HasIndex(row => new { row.ApplicationId, row.ResolvedAt });
            entity.HasIndex(row => new { row.ApplicationId, row.ReasonCode }).IsUnique()
                .HasFilter("\"Kind\" = 'REVIEWER' AND \"ResolvedAt\" IS NULL");
            entity.HasOne<SupportTicket>().WithMany().HasForeignKey(row => row.TicketId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<BankingApplication>().WithMany().HasForeignKey(row => row.ApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(row => row.RaisedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(row => row.ResolvedBy).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
