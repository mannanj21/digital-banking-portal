using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Identity;

internal sealed class AssistantIdentityFacts(PortalDbContext db)
{
    public Task<DateTimeOffset?> Joined(Guid customer, CancellationToken cancellation) => db.ConsentRecords
        .Where(row => row.UserId == customer && row.Purpose == "BANKING_DEMO")
        .OrderBy(row => row.GrantedAt).Select(row => (DateTimeOffset?)row.GrantedAt).FirstOrDefaultAsync(cancellation);

    public Task<string?> DisplayName(Guid agent, CancellationToken cancellation) => db.Users
        .Where(row => row.Id == agent && row.IsActive).Select(row => row.FullName).SingleOrDefaultAsync(cancellation);
}
