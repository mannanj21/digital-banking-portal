using Banking.Api.Modules.Identity;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Profiles;

internal sealed class CustomerProfile
{
    public Guid UserId { get; set; }
    public required string FullName { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public string? Mobile { get; set; }
    public string? AddressLine1 { get; set; }
    public string? AddressLine2 { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? PinCode { get; set; }
    public string? PanEncrypted { get; set; }
    public string? PanLast4 { get; set; }
    public string? PanHmac { get; set; }
    public string? AadhaarLast4 { get; set; }
    public string? EmploymentType { get; set; }
    public decimal? AnnualIncomeInr { get; set; }
    public bool EmailUpdatesEnabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public bool IsComplete => DateOfBirth.HasValue && Mobile is not null && AddressLine1 is not null && City is not null &&
        State is not null && PinCode is not null && PanEncrypted is not null && EmploymentType is not null && AnnualIncomeInr.HasValue;
}

internal static class ProfileSchema
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<CustomerProfile>(entity =>
        {
            entity.ToTable("customer_profiles").HasKey(profile => profile.UserId);
            entity.HasOne<PortalUser>().WithOne().HasForeignKey<CustomerProfile>(profile => profile.UserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(profile => profile.FullName).HasMaxLength(100);
            entity.Property(profile => profile.Mobile).HasMaxLength(13);
            entity.Property(profile => profile.AddressLine1).HasMaxLength(200);
            entity.Property(profile => profile.AddressLine2).HasMaxLength(200);
            entity.Property(profile => profile.City).HasMaxLength(100);
            entity.Property(profile => profile.State).HasMaxLength(60);
            entity.Property(profile => profile.PinCode).HasMaxLength(6);
            entity.Property(profile => profile.PanEncrypted).HasMaxLength(150);
            entity.Property(profile => profile.PanLast4).HasMaxLength(4);
            entity.Property(profile => profile.PanHmac).HasMaxLength(64);
            entity.Property(profile => profile.AadhaarLast4).HasMaxLength(4);
            entity.Property(profile => profile.EmploymentType).HasMaxLength(20);
            entity.Property(profile => profile.AnnualIncomeInr).HasPrecision(18, 2);
            entity.Property(profile => profile.EmailUpdatesEnabled).HasDefaultValue(true).HasSentinel(true);
            entity.HasIndex(profile => profile.PanHmac).IsUnique();
            entity.ToTable(table => table.HasCheckConstraint("ck_customer_income_nonnegative", "\"AnnualIncomeInr\" >= 0"));
        });
    }
}
