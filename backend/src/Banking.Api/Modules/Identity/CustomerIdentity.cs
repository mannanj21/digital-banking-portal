using Microsoft.AspNetCore.Identity;

namespace Banking.Api.Modules.Identity;

internal sealed record VerifiedCustomer(string FullName, string Email);

internal interface ICustomerIdentity
{
    Task<VerifiedCustomer?> GetVerifiedAsync(Guid customerId);
    Task UpdateDisplayNameAsync(Guid customerId, string name);
}

internal sealed class CustomerIdentity(UserManager<PortalUser> users) : ICustomerIdentity
{
    public async Task<VerifiedCustomer?> GetVerifiedAsync(Guid customerId)
    {
        var user = await users.FindByIdAsync(customerId.ToString());
        return user is { EmailConfirmed: true, IsActive: true, Email: not null } && await users.IsInRoleAsync(user, PortalRoles.Customer)
            ? new(user.FullName, user.Email)
            : null;
    }

    public async Task UpdateDisplayNameAsync(Guid customerId, string name)
    {
        var user = await users.FindByIdAsync(customerId.ToString()) ?? throw new InvalidOperationException("Customer identity unavailable.");
        if (user.FullName == name)
        {
            return;
        }
        user.FullName = name;
        if (!(await users.UpdateAsync(user)).Succeeded)
        {
            throw new InvalidOperationException("Customer display name could not be updated.");
        }
    }
}
