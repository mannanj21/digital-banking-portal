using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Identity;

internal interface IStaffDirectory
{
    Task<bool> IsLead(Guid id, CancellationToken cancellation);
    Task<Guid[]> Active(string role, bool leadsOnly, CancellationToken cancellation);
}

internal sealed class StaffDirectory(PortalDbContext db) : IStaffDirectory
{
    public Task<bool> IsLead(Guid id, CancellationToken cancellation) =>
        db.StaffProfiles.AnyAsync(row => row.UserId == id && row.IsActive && row.IsLead, cancellation);

    public Task<Guid[]> Active(string role, bool leadsOnly, CancellationToken cancellation) =>
        (from profile in db.StaffProfiles
         join user in db.Users on profile.UserId equals user.Id
         join assignment in db.UserRoles on user.Id equals assignment.UserId
         join entry in db.Roles on assignment.RoleId equals entry.Id
         where profile.IsActive && user.IsActive && entry.Name == role && (!leadsOnly || profile.IsLead)
         select user.Id).ToArrayAsync(cancellation);
}
