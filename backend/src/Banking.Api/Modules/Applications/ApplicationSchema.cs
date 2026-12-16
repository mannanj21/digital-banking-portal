using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Products;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Applications;

internal static class ApplicationStatus
{
    public const string Draft = "DRAFT";
    public const string Submitted = "SUBMITTED";
    public const string UnderReview = "UNDER_REVIEW";
    public const string InfoRequested = "INFO_REQUESTED";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Withdrawn = "WITHDRAWN";
    public const string Expired = "EXPIRED";

    public static bool IsActive(string status) => status is Draft or Submitted or UnderReview or InfoRequested;
}

internal sealed class BankingApplication
{
    public Guid Id { get; set; }
    public required string ReferenceNo { get; set; }
    public Guid CustomerId { get; set; }
    public Guid ProductId { get; set; }
    public string Status { get; set; } = ApplicationStatus.Draft;
    public required string FormData { get; set; }
    public bool IncomeReviewRequired { get; set; }
    public Guid? AssignedReviewerId { get; set; }
    public string? RejectionReasonCode { get; set; }
    public string? DecisionNote { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public long RowVersion { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class ApplicationInfoRequest
{
    public Guid Id { get; set; }
    public Guid ApplicationId { get; set; }
    public Guid RequestedBy { get; set; }
    public required string Message { get; set; }
    public required string[] RequestedFields { get; set; }
    public required string[] RequestedDocumentTypes { get; set; }
    public required string DocumentBaselines { get; set; }
    public string[] CompletedFormFields { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

internal sealed class ApplicationSnapshot
{
    public Guid Id { get; set; }
    public Guid ApplicationId { get; set; }
    public int Revision { get; set; }
    public required string ProtectedProfileData { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid ActorId { get; set; }
}

internal sealed class ApplicationTransition
{
    public Guid Id { get; set; }
    public Guid ApplicationId { get; set; }
    public string? FromStatus { get; set; }
    public required string ToStatus { get; set; }
    public Guid? ActorId { get; set; }
    public required string ActorRole { get; set; }
    public required string Reason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal static class ApplicationSchema
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<BankingApplication>(entity =>
        {
            entity.ToTable("applications");
            entity.Property(app => app.ReferenceNo).HasMaxLength(35);
            entity.Property(app => app.Status).HasMaxLength(20);
            entity.Property(app => app.FormData).HasColumnType("jsonb");
            entity.Property(app => app.RejectionReasonCode).HasMaxLength(40);
            entity.Property(app => app.DecisionNote).HasMaxLength(500);
            entity.Property(app => app.RowVersion).IsConcurrencyToken();
            entity.HasIndex(app => app.ReferenceNo).IsUnique();
            entity.HasIndex(app => new { app.CustomerId, app.ProductId }).IsUnique()
                .HasFilter("\"Status\" IN ('DRAFT','SUBMITTED','UNDER_REVIEW','INFO_REQUESTED')");
            entity.HasIndex(app => new { app.CustomerId, app.Status, app.CreatedAt });
            entity.HasIndex(app => new { app.Status, app.AssignedReviewerId, app.SubmittedAt });
            entity.HasIndex(app => new { app.Status, app.ExpiresAt });
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(app => app.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Product>().WithMany().HasForeignKey(app => app.ProductId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(app => app.AssignedReviewerId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ApplicationInfoRequest>(entity =>
        {
            entity.ToTable("application_info_requests");
            entity.Property(row => row.Message).HasMaxLength(500);
            entity.Property(row => row.DocumentBaselines).HasColumnType("jsonb");
            entity.HasIndex(row => row.ApplicationId).IsUnique().HasFilter("\"ResolvedAt\" IS NULL");
            entity.HasOne<BankingApplication>().WithMany().HasForeignKey(row => row.ApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(row => row.RequestedBy).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ApplicationSnapshot>(entity =>
        {
            entity.ToTable("application_profile_snapshots");
            entity.HasIndex(row => new { row.ApplicationId, row.Revision }).IsUnique();
            entity.HasOne<BankingApplication>().WithMany().HasForeignKey(row => row.ApplicationId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ApplicationTransition>(entity =>
        {
            entity.ToTable("application_status_history");
            entity.Property(row => row.FromStatus).HasMaxLength(20);
            entity.Property(row => row.ToStatus).HasMaxLength(20);
            entity.Property(row => row.ActorRole).HasMaxLength(20);
            entity.Property(row => row.Reason).HasMaxLength(60);
            entity.HasIndex(row => new { row.ApplicationId, row.CreatedAt });
            entity.HasOne<BankingApplication>().WithMany().HasForeignKey(row => row.ApplicationId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
