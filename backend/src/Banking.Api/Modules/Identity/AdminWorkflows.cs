using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Tickets;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Identity;

internal sealed partial class IdentityWorkflows
{
    public async Task<IResult> Invite(HttpContext http, StaffInviteRequest input)
    {
        var actor = SessionIdentity.From(http.User)!;
        if (!await Recent(actor))
        {
            return Error(403, "STEP_UP_REQUIRED");
        }
        var validation = new StaffInviteValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Invalid(validation);
        }
        if (await users.FindByEmailAsync(input.Email) is not null)
        {
            return Error(409, "EMAIL_UNAVAILABLE");
        }
        var user = new PortalUser
        {
            Id = Guid.NewGuid(),
            Email = input.Email,
            UserName = input.Email,
            FullName = input.FullName.Trim(),
            IsActive = false,
        };
        Ensure(await users.CreateAsync(user));
        Ensure(await users.AddToRoleAsync(user, input.Role));
        db.StaffProfiles.Add(new StaffProfile { UserId = user.Id, Team = input.Team.Trim(), IsLead = input.IsLead });
        var raw = AuthSessions.NewToken();
        db.StaffInvites.Add(new StaffInvite
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            CreatedBy = actor.UserId,
            ExpiresAt = Now.AddHours(48),
            TokenHash = AuthSessions.Hash(raw),
        });
        mail.Queue(user.Email!, "Your portal staff invitation", "Use this link to accept your staff invitation.", "/accept-invite", raw);
        await Record(http, "STAFF_INVITED", user.Id);
        return Results.Accepted();
    }

    public async Task<IResult> AcceptInvite(HttpContext http, TokenPasswordRequest input)
    {
        if (!IdentityInput.ValidToken(input.Token))
        {
            return Error(400, "TOKEN_INVALID");
        }
        var hash = AuthSessions.Hash(input.Token);
        var invite = await db.StaffInvites.SingleOrDefaultAsync(row => row.TokenHash == hash && row.UsedAt == null && row.ExpiresAt > Now);
        if (invite is null || await users.FindByIdAsync(invite.UserId.ToString()) is not { IsActive: false } user ||
            await db.StaffProfiles.FindAsync(invite.UserId) is not { } profile)
        {
            return Error(400, "TOKEN_INVALID");
        }
        if (!await PasswordAllowed(user, input.Password))
        {
            return BadPassword();
        }
        user.IsActive = true;
        user.EmailConfirmed = true;
        Ensure(await users.AddPasswordAsync(user, input.Password));
        profile.IsActive = true;
        invite.UsedAt = Now;
        await Record(http, "STAFF_INVITE_ACCEPTED", user.Id);
        return Challenge(http, user);
    }

    public async Task<IResult> Staff(HttpContext http, int? page, int? pageSize)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (offset, limit) = Page(page, pageSize);
        var now = Now;
        var data = await (from profile in db.StaffProfiles.AsNoTracking()
                          join user in db.Users on profile.UserId equals user.Id
                          join assignment in db.UserRoles on user.Id equals assignment.UserId
                          join role in db.Roles on assignment.RoleId equals role.Id
                          orderby user.FullName, user.Id
                          let outstandingInvite = db.StaffInvites.Where(invite => invite.UserId == user.Id && invite.UsedAt == null)
                              .Max(invite => (DateTimeOffset?)invite.ExpiresAt)
                          select new StaffSummary(user.Id, user.FullName, user.Email!, role.Name!, profile.Team, profile.IsLead, profile.IsActive,
                              profile.IsActive ? "ACTIVE" : outstandingInvite > now ? "INVITED" :
                              outstandingInvite != null ? "INVITATION_EXPIRED" : "DEACTIVATED"))
            .Skip(offset).Take(limit).ToListAsync();
        return Results.Ok(data);
    }

    public async Task<IResult> AuditLog(HttpContext http, int? page, int? pageSize)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (offset, limit) = Page(page, pageSize);
        var rows = await db.AuditLogs.AsNoTracking().OrderByDescending(row => row.Sequence).Skip(offset).Take(limit)
            .Select(row => new AuditSummary(row.Id, row.OccurredAt, row.ActorRole, row.Action, row.EntityType, row.EntityId, row.CorrelationId))
            .ToListAsync();
        return Results.Ok(rows);
    }

    public async Task<IResult> StaffSecurity(HttpContext http, Guid id, bool deactivate)
    {
        var actor = SessionIdentity.From(http.User)!;
        if (!await Recent(actor))
        {
            return Error(403, "STEP_UP_REQUIRED");
        }
        if (actor.UserId == id)
        {
            return Error(409, "SELF_ADMIN_CHANGE");
        }
        var profile = await db.StaffProfiles.FindAsync(id);
        var user = await users.FindByIdAsync(id.ToString());
        if (profile is null || user is null)
        {
            return Results.NotFound();
        }
        if (!deactivate && !profile.IsActive)
        {
            return Error(409, "STAFF_INACTIVE");
        }
        if (deactivate)
        {
            if (!profile.IsActive && !await db.StaffInvites.AnyAsync(invite => invite.UserId == id && invite.UsedAt == null))
            {
                return Results.NoContent();
            }
            user.IsActive = false;
            profile.IsActive = false;
            Ensure(await users.UpdateAsync(user));
            await sessions.RevokeAsync(id);
            await Invalidate(id, MfaChallenge, ResetPassword, ChangeAddress);
            await db.StaffInvites.Where(invite => invite.UserId == id && invite.UsedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(invite => invite.UsedAt, Now));
            if (await users.IsInRoleAsync(user, PortalRoles.Reviewer))
            {
                await http.RequestServices.GetRequiredService<IReviewReassignment>().Requeue(http, id);
            }
            if (await users.IsInRoleAsync(user, PortalRoles.Agent))
            {
                await http.RequestServices.GetRequiredService<ITicketReassignment>().Requeue(http, id);
            }
        }
        else
        {
            await ClearMfa(user);
            mail.Queue(user.Email!, "Staff authenticator reset", "Your staff authenticator was reset. Enroll again at your next sign-in.");
        }
        await Record(http, deactivate ? "STAFF_DEACTIVATED" : "STAFF_MFA_RESET", id);
        return Results.NoContent();
    }

    public async Task SeedAdmin(string email, string password, string fullName)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(91824001)");
        var user = new PortalUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FullName = fullName.Trim(),
        };
        if (!IdentityInput.ValidEmail(email) || !IdentityInput.ValidName(fullName) || !await PasswordAllowed(user, password))
        {
            throw new InvalidOperationException("The bootstrap administrator configuration is invalid.");
        }
        var existing = await users.FindByEmailAsync(email);
        if (existing is not null && await users.IsInRoleAsync(existing, PortalRoles.Admin))
        {
            return;
        }
        if (existing is not null || (await users.GetUsersInRoleAsync(PortalRoles.Admin)).Count != 0)
        {
            throw new InvalidOperationException("The bootstrap administrator can only be seeded into an uninitialized portal.");
        }
        Ensure(await users.CreateAsync(user, password));
        Ensure(await users.AddToRoleAsync(user, PortalRoles.Admin));
        db.StaffProfiles.Add(new StaffProfile { UserId = user.Id, IsActive = true, Team = "Administration" });
        await audit.AppendAsync("ADMIN_SEEDED", "IDENTITY", user.Id, null, "System", Guid.NewGuid().ToString("N"), null);
        await transaction.CommitAsync();
    }

    private static (int Offset, int Limit) Page(int? page, int? size)
    {
        var limit = Math.Clamp(size ?? 25, 1, 100);
        return ((Math.Clamp(page ?? 1, 1, 1000) - 1) * limit, limit);
    }
}
