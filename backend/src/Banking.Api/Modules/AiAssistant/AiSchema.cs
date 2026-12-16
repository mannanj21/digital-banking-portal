using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Tickets;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.AiAssistant;

internal sealed class AiAnalysis
{
    public Guid Id { get; set; }
    public Guid TicketId { get; set; }
    public Guid RequestedBy { get; set; }
    public long TicketVersion { get; set; }
    public required string ContextKey { get; set; }
    public required string ModelId { get; set; }
    public required string PromptVersion { get; set; }
    public required string PlaybookVersion { get; set; }
    public string Status { get; set; } = "RUNNING";
    public string? Output { get; set; }
    public string[] RuleCodes { get; set; } = [];
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    public long? LatencyMs { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed class AiFeedback
{
    public Guid Id { get; set; }
    public Guid AnalysisId { get; set; }
    public Guid AgentId { get; set; }
    public required string ItemType { get; set; }
    public int ItemIndex { get; set; }
    public required string Outcome { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed record PlaybookTemplate(string Code, string Category, string Tone, string Body, string Guard,
    string? PairedAction, string Version = "v1", bool IsActive = true);
internal sealed record PlaybookPolicy(string Code, string Rule, string Version = "v1", bool IsActive = true);

internal static class AiSchema
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<OpenRouterAttempt>(entity =>
        {
            entity.ToTable("openrouter_attempts");
            entity.HasIndex(row => row.CreatedAt);
        });
        model.Entity<AiAnalysis>(entity =>
        {
            entity.ToTable("ai_analyses");
            entity.Property(row => row.ContextKey).HasMaxLength(64);
            entity.Property(row => row.ModelId).HasMaxLength(120);
            entity.Property(row => row.PromptVersion).HasMaxLength(32);
            entity.Property(row => row.PlaybookVersion).HasMaxLength(64);
            entity.Property(row => row.Status).HasMaxLength(16);
            entity.Property(row => row.Output).HasColumnType("jsonb");
            entity.HasIndex(row => new { row.TicketId, row.CreatedAt });
            entity.HasIndex(row => row.TicketId).IsUnique().HasFilter("\"Status\" = 'RUNNING'");
            entity.HasIndex(row => new { row.RequestedBy, row.CreatedAt });
            entity.HasOne<SupportTicket>().WithMany().HasForeignKey(row => row.TicketId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(row => row.RequestedBy).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<AiFeedback>(entity =>
        {
            entity.ToTable("ai_feedback");
            entity.Property(row => row.ItemType).HasMaxLength(12);
            entity.Property(row => row.Outcome).HasMaxLength(12);
            entity.HasIndex(row => new { row.AnalysisId, row.AgentId, row.ItemType, row.ItemIndex }).IsUnique();
            entity.HasOne<AiAnalysis>().WithMany().HasForeignKey(row => row.AnalysisId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(row => row.AgentId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<PlaybookTemplate>(entity =>
        {
            entity.ToTable("playbook_templates").HasKey(row => row.Code);
            entity.Property(row => row.Code).HasMaxLength(24);
            entity.HasData(PlaybookSeed.Templates);
        });
        model.Entity<PlaybookPolicy>(entity =>
        {
            entity.ToTable("playbook_policies").HasKey(row => row.Code);
            entity.Property(row => row.Code).HasMaxLength(24);
            entity.HasData(PlaybookSeed.Policies);
        });
    }
}
