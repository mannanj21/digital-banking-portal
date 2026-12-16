using Banking.Api.Modules.Identity;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Profiles;

internal sealed record ApplicationProfileFacts(string FullName, string Email, DateOnly? DateOfBirth, string? Mobile,
    string? AddressLine1, string? AddressLine2, string? City, string? State, string? PinCode,
    string? PanEncrypted, string? PanLast4, string? AadhaarLast4, string? EmploymentType,
    decimal? AnnualIncomeInr, bool EmailUpdatesEnabled, bool IsComplete);

internal interface IApplicationProfiles
{
    Task<ApplicationProfileFacts?> Get(Guid customerId, CancellationToken cancellationToken);
}

internal sealed class ApplicationProfiles(PortalDbContext db, ICustomerIdentity identity) : IApplicationProfiles
{
    public async Task<ApplicationProfileFacts?> Get(Guid customerId, CancellationToken cancellationToken)
    {
        var owner = await identity.GetVerifiedAsync(customerId);
        if (owner is null)
        {
            return null;
        }
        var profile = await db.CustomerProfiles.AsNoTracking().SingleOrDefaultAsync(row => row.UserId == customerId, cancellationToken);
        return new(profile?.FullName ?? owner.FullName, owner.Email, profile?.DateOfBirth, profile?.Mobile,
            profile?.AddressLine1, profile?.AddressLine2, profile?.City, profile?.State, profile?.PinCode,
            profile?.PanEncrypted, profile?.PanLast4, profile?.AadhaarLast4, profile?.EmploymentType,
            profile?.AnnualIncomeInr, profile?.EmailUpdatesEnabled ?? true, profile?.IsComplete ?? false);
    }
}
