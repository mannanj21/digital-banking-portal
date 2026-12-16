using System.Globalization;
using Banking.Api.Modules.Audit;
using Banking.Api.Modules.Identity;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Profiles;

internal static class ProfileEndpoints
{
    public static void MapCustomerProfiles(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/me").WithTags("Customer profile")
            .RequireAuthorization(policy => policy.RequireRole(PortalRoles.Customer));
        group.MapGet("/profile", (HttpContext http, ProfileWorkflows profiles) => profiles.Get(http))
            .WithName("GetCustomerProfile").Produces<CustomerProfileResponse>();
        group.MapGet("/profile/options", () => new ProfileOptions(ProfileRules.States, ProfileRules.Employment))
            .WithName("GetCustomerProfileOptions");

        var writes = group.MapGroup("").AddEndpointFilter<IdentityMutationFilter>();
        writes.MapPut("/profile", (HttpContext http, UpdateProfileRequest input, ProfileWorkflows profiles) => profiles.Update(http, input))
            .WithName("UpdateCustomerProfile").Produces<CustomerProfileResponse>().ProducesValidationProblem().ProducesProblem(409);
        writes.MapPatch("/notification-preferences", (HttpContext http, UpdateNotificationPreferences input, ProfileWorkflows profiles) =>
            profiles.Preferences(http, input)).WithName("UpdateNotificationPreferences").Produces<NotificationPreferences>().ProducesValidationProblem();
    }
}

internal sealed class ProfileWorkflows(PortalDbContext db, ICustomerIdentity identity, IAuditTrail audit,
    PanProtection protection, ProfileValidator validator, TimeProvider clock)
{
    public async Task<IResult> Get(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        var actor = SessionIdentity.From(http.User)!;
        var account = await identity.GetVerifiedAsync(actor.UserId);
        if (account is null)
        {
            return Results.Unauthorized();
        }
        var profile = await db.CustomerProfiles.AsNoTracking().SingleOrDefaultAsync(row => row.UserId == actor.UserId);
        return Results.Ok(Response(account, profile));
    }

    public async Task<IResult> Update(HttpContext http, UpdateProfileRequest input)
    {
        var result = validator.Validate(input);
        if (!result.IsValid)
        {
            return Results.ValidationProblem(result.Errors.GroupBy(error => error.PropertyName)
                .ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage).ToArray()));
        }
        var actor = SessionIdentity.From(http.User)!;
        var account = await identity.GetVerifiedAsync(actor.UserId);
        if (account is null)
        {
            return Results.Unauthorized();
        }
        ProtectedPan? pan = null;
        if (ProfileRules.NormalizePan(input.Pan) is { } normalized)
        {
            pan = protection.Protect(actor.UserId, normalized);
            if (await db.CustomerProfiles.AnyAsync(profile => profile.UserId != actor.UserId && profile.PanHmac == pan.Hmac))
            {
                return Results.Problem(statusCode: 409, extensions: new Dictionary<string, object?> { ["code"] = "PAN_UNAVAILABLE" });
            }
        }

        var profile = await GetOrCreate(actor.UserId, account);
        profile.FullName = input.FullName.Trim();
        profile.DateOfBirth = input.DateOfBirth;
        profile.Mobile = ProfileRules.NormalizeMobile(input.Mobile);
        profile.AddressLine1 = input.AddressLine1.Trim();
        profile.AddressLine2 = ProfileRules.Optional(input.AddressLine2);
        profile.City = input.City.Trim();
        profile.State = input.State;
        profile.PinCode = input.PinCode;
        profile.AadhaarLast4 = ProfileRules.Optional(input.AadhaarLast4);
        profile.EmploymentType = ProfileRules.Optional(input.EmploymentType);
        profile.AnnualIncomeInr = input.AnnualIncomeInr;
        if (pan is not null)
        {
            profile.PanEncrypted = pan.Encrypted;
            profile.PanLast4 = pan.Last4;
            profile.PanHmac = pan.Hmac;
        }
        profile.UpdatedAt = clock.GetUtcNow();
        await identity.UpdateDisplayNameAsync(actor.UserId, profile.FullName);
        await Record(http, actor, "PROFILE_UPDATED");
        return Results.Ok(Response(account, profile));
    }

    public async Task<IResult> Preferences(HttpContext http, UpdateNotificationPreferences input)
    {
        if (input.EmailUpdatesEnabled is not { } enabled)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["emailUpdatesEnabled"] = ["Choose true or false."] });
        }
        var actor = SessionIdentity.From(http.User)!;
        var account = await identity.GetVerifiedAsync(actor.UserId);
        if (account is null)
        {
            return Results.Unauthorized();
        }
        var profile = await GetOrCreate(actor.UserId, account);
        profile.EmailUpdatesEnabled = enabled;
        profile.UpdatedAt = clock.GetUtcNow();
        await Record(http, actor, "NOTIFICATION_PREFERENCES_UPDATED");
        return Results.Ok(new NotificationPreferences(enabled));
    }

    private async Task<CustomerProfile> GetOrCreate(Guid id, VerifiedCustomer account)
    {
        var stored = await db.CustomerProfiles.FindAsync(id);
        if (stored is not null)
        {
            return stored;
        }
        var profile = new CustomerProfile { UserId = id, FullName = account.FullName, CreatedAt = clock.GetUtcNow() };
        db.CustomerProfiles.Add(profile);
        return profile;
    }

    private Task Record(HttpContext http, SessionIdentity actor, string action) => audit.AppendAsync(action, "CUSTOMER_PROFILE", actor.UserId,
        actor.UserId, actor.Role, http.TraceIdentifier, http.Connection.RemoteIpAddress?.ToString());

    private static CustomerProfileResponse Response(VerifiedCustomer account, CustomerProfile? profile) => new(
        profile?.FullName ?? account.FullName, account.Email, profile?.DateOfBirth, profile?.Mobile, profile?.AddressLine1,
        profile?.AddressLine2, profile?.City, profile?.State, profile?.PinCode, profile?.PanLast4 is { } suffix ? $"******{suffix}" : null,
        profile?.AadhaarLast4, profile?.EmploymentType, profile?.AnnualIncomeInr?.ToString("0.00", CultureInfo.InvariantCulture),
        profile?.EmailUpdatesEnabled ?? true, profile?.IsComplete ?? false);
}
