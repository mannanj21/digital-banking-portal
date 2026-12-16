using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Identity;

public sealed class PortalUser : IdentityUser<Guid>
{
    public string FullName { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

internal static class PortalRoles
{
    public const string Customer = "Customer";
    public const string Agent = "SupportAgent";
    public const string Reviewer = "OpsReviewer";
    public const string Admin = "Admin";

    public static bool IsStaff(string role) => role != Customer;
}

internal sealed class StaffProfile
{
    public Guid UserId { get; set; }
    public required string Team { get; set; }
    public bool IsLead { get; set; }
    public bool IsActive { get; set; }
}

internal sealed class ConsentRecord
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Purpose { get; set; }
    public required string PolicyVersion { get; set; }
    public DateTimeOffset GrantedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

internal sealed class SessionFamily
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Role { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset? StepUpAt { get; set; }

    public bool IsUsable(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now &&
        now - LastSeenAt < TimeSpan.FromMinutes(PortalRoles.IsStaff(Role) ? 15 : 30);
}

internal sealed class RefreshToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid FamilyId { get; set; }
    public required string TokenHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedBy { get; set; }
    public string? CreatedIp { get; set; }
    public string? UserAgent { get; set; }
}

internal sealed class CredentialToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Purpose { get; set; }
    public required string TokenHash { get; set; }
    public string? ProtectedValue { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}

internal sealed class StaffInvite
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string TokenHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

internal static class IdentitySchema
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<PortalUser>(entity =>
        {
            entity.ToTable("identity_users");
            entity.Property(user => user.FullName).HasMaxLength(100);
            entity.HasIndex(user => user.NormalizedEmail).IsUnique();
        });
        model.Entity<IdentityRole<Guid>>(entity =>
        {
            entity.ToTable("identity_roles");
            entity.HasData(Role("01", PortalRoles.Customer), Role("02", PortalRoles.Agent),
                Role("03", PortalRoles.Reviewer), Role("04", PortalRoles.Admin));
        });
        model.Entity<IdentityUserRole<Guid>>(entity =>
        {
            entity.ToTable("identity_user_roles");
            entity.HasIndex(role => role.UserId).IsUnique();
        });
        model.Entity<IdentityUserClaim<Guid>>().ToTable("identity_user_claims");
        model.Entity<IdentityRoleClaim<Guid>>().ToTable("identity_role_claims");
        model.Entity<IdentityUserLogin<Guid>>().ToTable("identity_user_logins");
        model.Entity<IdentityUserToken<Guid>>().ToTable("identity_user_tokens");

        model.Entity<StaffProfile>(entity =>
        {
            entity.ToTable("staff_profiles").HasKey(profile => profile.UserId);
            entity.Property(profile => profile.Team).HasMaxLength(80);
            entity.HasOne<PortalUser>().WithOne().HasForeignKey<StaffProfile>(profile => profile.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ConsentRecord>(entity =>
        {
            entity.ToTable("consent_records");
            entity.Property(consent => consent.Purpose).HasMaxLength(60);
            entity.Property(consent => consent.PolicyVersion).HasMaxLength(20);
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(consent => consent.UserId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<SessionFamily>(entity =>
        {
            entity.ToTable("session_families");
            entity.Property(session => session.Role).HasMaxLength(20);
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(session => session.UserId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<RefreshToken>(entity =>
        {
            entity.ToTable("refresh_tokens");
            entity.Property(token => token.TokenHash).HasMaxLength(64);
            entity.Property(token => token.CreatedIp).HasMaxLength(45);
            entity.Property(token => token.UserAgent).HasMaxLength(255);
            entity.HasIndex(token => token.TokenHash).IsUnique();
            entity.HasOne<SessionFamily>().WithMany().HasForeignKey(token => token.FamilyId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(token => token.UserId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<CredentialToken>(entity =>
        {
            entity.ToTable("credential_tokens");
            entity.Property(token => token.Purpose).HasMaxLength(24);
            entity.Property(token => token.TokenHash).HasMaxLength(64);
            entity.HasIndex(token => new { token.Purpose, token.TokenHash });
            entity.HasIndex(token => new { token.UserId, token.Purpose });
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(token => token.UserId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<StaffInvite>(entity =>
        {
            entity.ToTable("staff_invites");
            entity.Property(invite => invite.TokenHash).HasMaxLength(64);
            entity.HasIndex(invite => invite.TokenHash).IsUnique();
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(invite => invite.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PortalUser>().WithMany().HasForeignKey(invite => invite.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static IdentityRole<Guid> Role(string suffix, string name)
    {
        var id = Guid.Parse($"614dce4e-aa7d-4d04-a26a-10636d8175{suffix}");
        return new IdentityRole<Guid> { Id = id, Name = name, NormalizedName = name.ToUpperInvariant(), ConcurrencyStamp = id.ToString() };
    }
}
