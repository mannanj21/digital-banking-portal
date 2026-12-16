using Banking.Api.Modules.Audit;
using Banking.Api.Modules.Notifications;
using Banking.Api.Persistence;
using FluentValidation.Results;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Identity;

internal sealed partial class IdentityWorkflows
{
    private readonly PortalDbContext db;
    private readonly UserManager<PortalUser> users;
    private readonly AuthSessions sessions;
    private readonly ISecurityMail mail;
    private readonly ISecurityNotifications notifications;
    private readonly IAuditTrail audit;
    private readonly IDataProtectionProvider keys;
    private readonly TimeProvider clock;

    public IdentityWorkflows(PortalDbContext db, UserManager<PortalUser> users, AuthSessions sessions,
        ISecurityMail mail, ISecurityNotifications notifications, IAuditTrail audit, IDataProtectionProvider keys, TimeProvider clock)
    {
        this.db = db;
        this.users = users;
        this.sessions = sessions;
        this.mail = mail;
        this.notifications = notifications;
        this.audit = audit;
        this.keys = keys;
        this.clock = clock;
    }

    private const string VerifyAddress = "VERIFY_EMAIL";
    private const string ChangeAddress = "CHANGE_EMAIL";
    private const string ResetPassword = "RESET_PASSWORD";
    private const string MfaChallenge = "MFA_CHALLENGE";
    private const string RecoveryCode = "RECOVERY_CODE";
    private const string TotpReplay = "TOTP_REPLAY";
    private DateTimeOffset Now => clock.GetUtcNow();

    public async Task<IResult> Register(HttpContext http, RegisterRequest input)
    {
        var validation = new RegisterValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Invalid(validation);
        }
        var user = new PortalUser { Id = Guid.NewGuid(), Email = input.Email, UserName = input.Email, FullName = input.FullName.Trim() };
        if (!await PasswordAllowed(user, input.Password))
        {
            return BadPassword();
        }
        var existing = await users.FindByEmailAsync(input.Email);
        if (existing is not null)
        {
            if (existing.IsActive && !existing.EmailConfirmed && !await db.CredentialTokens.AnyAsync(token =>
                token.UserId == existing.Id && token.Purpose == VerifyAddress && token.UsedAt == null && token.ExpiresAt > Now))
            {
                QueueVerification(existing);
            }
            return Results.Accepted();
        }
        Ensure(await users.CreateAsync(user, input.Password));
        Ensure(await users.AddToRoleAsync(user, PortalRoles.Customer));
        db.ConsentRecords.Add(new ConsentRecord
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Purpose = "BANKING_DEMO",
            PolicyVersion = IdentityInput.PolicyVersion,
            GrantedAt = Now,
        });
        QueueVerification(user);
        await Record(http, "CUSTOMER_REGISTERED", user.Id);
        return Results.Accepted();
    }

    public async Task<IResult> VerifyEmail(HttpContext http, TokenRequest input)
    {
        var token = await Find(input.Token, VerifyAddress, ChangeAddress);
        if (token is null || await users.FindByIdAsync(token.UserId.ToString()) is not { IsActive: true } user)
        {
            return Error(400, "TOKEN_INVALID");
        }
        if (token.Purpose == ChangeAddress)
        {
            var email = keys.CreateProtector("Banking.EmailChange.v1").Unprotect(token.ProtectedValue!);
            if (await users.FindByEmailAsync(email) is { } owner && owner.Id != user.Id)
            {
                return Error(409, "EMAIL_UNAVAILABLE");
            }
            user.Email = email;
            user.UserName = email;
            await sessions.RevokeAsync(user.Id);
            await Invalidate(user.Id, ResetPassword, MfaChallenge);
            AuthSessions.Clear(http);
        }
        user.EmailConfirmed = true;
        Ensure(await users.UpdateAsync(user));
        token.UsedAt = Now;
        token.ProtectedValue = null;
        await Record(http, token.Purpose == ChangeAddress ? "EMAIL_CHANGED" : "EMAIL_VERIFIED", user.Id);
        return Results.NoContent();
    }

    public async Task<IResult> Login(HttpContext http, LoginRequest input)
    {
        if (!IdentityInput.ValidEmail(input.Email) || input.Password is not { Length: >= 1 and <= 128 })
        {
            await Record(http, "LOGIN_FAILED", null);
            return Error(401, "AUTH_INVALID");
        }
        var user = await users.FindByEmailAsync(input.Email);
        if (user is not { IsActive: true, EmailConfirmed: true } || await users.IsLockedOutAsync(user))
        {
            _ = users.PasswordHasher.HashPassword(new PortalUser(), input.Password);
            await Record(http, "LOGIN_FAILED", user?.Id);
            return Error(401, "AUTH_INVALID");
        }
        if (!await users.CheckPasswordAsync(user, input.Password))
        {
            await Failed(http, user, "LOGIN_FAILED");
            return Error(401, "AUTH_INVALID");
        }
        var role = await RoleOf(user);
        if (PortalRoles.IsStaff(role) || user.TwoFactorEnabled)
        {
            return Challenge(http, user);
        }
        Ensure(await users.ResetAccessFailedCountAsync(user));
        sessions.Start(http, user, role);
        await Record(http, "LOGIN_SUCCEEDED", user.Id, new SessionIdentity(user.Id, Guid.Empty, role));
        return Results.Ok(new AuthenticationState("authenticated", role));
    }

    public async Task<IResult> Refresh(HttpContext http)
    {
        var (family, reused) = await sessions.RotateAsync(http);
        if (reused)
        {
            await Record(http, "REFRESH_REUSE_DETECTED", family!.UserId, new SessionIdentity(family.UserId, family.Id, family.Role));
        }
        if (family is null || reused)
        {
            AuthSessions.Clear(http);
            return Error(401, "SESSION_UNAVAILABLE");
        }
        return Results.Ok(new AuthenticationState("authenticated", family.Role));
    }

    public async Task<IResult> Logout(HttpContext http, bool all)
    {
        var identity = SessionIdentity.From(http.User)!;
        await sessions.RevokeAsync(identity.UserId, all ? null : identity.FamilyId);
        AuthSessions.Clear(http);
        await Record(http, all ? "LOGOUT_ALL" : "LOGOUT", identity.UserId);
        return Results.NoContent();
    }

    public async Task<IResult> Forgot(HttpContext http, EmailRequest input)
    {
        if (IdentityInput.ValidEmail(input.Email) && await users.FindByEmailAsync(input.Email) is { IsActive: true, EmailConfirmed: true } user)
        {
            await Invalidate(user.Id, ResetPassword);
            var raw = NewCredential(user.Id, ResetPassword, TimeSpan.FromMinutes(30));
            mail.Queue(user.Email!, "Reset your portal password", "Use this link to reset your portal password.", "/reset-password", raw);
        }
        await Record(http, "PASSWORD_RESET_REQUESTED", null);
        return Results.Accepted();
    }

    public async Task<IResult> Reset(HttpContext http, TokenPasswordRequest input)
    {
        var token = await Find(input.Token, ResetPassword, ResetPassword);
        if (token is null || await users.FindByIdAsync(token.UserId.ToString()) is not { IsActive: true, EmailConfirmed: true } user)
        {
            return Error(400, "TOKEN_INVALID");
        }
        if (!await PasswordAllowed(user, input.Password))
        {
            return BadPassword();
        }
        Ensure(await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), input.Password));
        Ensure(await users.SetLockoutEndDateAsync(user, null));
        Ensure(await users.ResetAccessFailedCountAsync(user));
        await PasswordChanged(http, user);
        return Results.NoContent();
    }

    public async Task<IResult> Me(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        var identity = SessionIdentity.From(http.User)!;
        var user = await users.FindByIdAsync(identity.UserId.ToString());
        if (user is not { IsActive: true, EmailConfirmed: true })
        {
            return Results.Unauthorized();
        }
        var expires = await sessions.RecentStepUpExpiresAt(identity);
        return Results.Ok(new CurrentSession(identity.Role, user.FullName, user.Email!, user.TwoFactorEnabled, expires is not null, expires));
    }

    public async Task<IResult> StepUp(HttpContext http, StepUpRequest input)
    {
        var identity = SessionIdentity.From(http.User)!;
        var user = await users.FindByIdAsync(identity.UserId.ToString());
        if (user is null || input.Password is not { Length: >= 1 and <= 128 } || await users.IsLockedOutAsync(user) ||
            !await users.CheckPasswordAsync(user, input.Password) || (user.TwoFactorEnabled && !await VerifyTotp(user, input.Code)))
        {
            if (user is not null && !await users.IsLockedOutAsync(user))
            {
                await Failed(http, user, "STEP_UP_FAILED");
            }
            return Error(401, "AUTH_INVALID");
        }
        Ensure(await users.ResetAccessFailedCountAsync(user));
        var family = await db.SessionFamilies.FindAsync(identity.FamilyId);
        family!.StepUpAt = Now;
        await Record(http, "STEP_UP_SUCCEEDED", user.Id);
        return Results.NoContent();
    }

    public async Task<IResult> ChangePassword(HttpContext http, PasswordChangeRequest input)
    {
        var identity = SessionIdentity.From(http.User)!;
        if (!await Recent(identity))
        {
            return Error(403, "STEP_UP_REQUIRED");
        }
        var user = (await users.FindByIdAsync(identity.UserId.ToString()))!;
        if (input.CurrentPassword is not { Length: >= 1 and <= 128 } || !await users.CheckPasswordAsync(user, input.CurrentPassword))
        {
            return Error(401, "AUTH_INVALID");
        }
        if (!await PasswordAllowed(user, input.NewPassword))
        {
            return BadPassword();
        }
        Ensure(await users.ChangePasswordAsync(user, input.CurrentPassword, input.NewPassword));
        await PasswordChanged(http, user);
        return Results.NoContent();
    }

    public async Task<IResult> ChangeEmail(HttpContext http, EmailRequest input)
    {
        var identity = SessionIdentity.From(http.User)!;
        if (!await Recent(identity))
        {
            return Error(403, "STEP_UP_REQUIRED");
        }
        if (!IdentityInput.ValidEmail(input.Email))
        {
            return Error(400, "INPUT_INVALID");
        }
        if (await users.FindByEmailAsync(input.Email) is not null)
        {
            return Error(409, "EMAIL_UNAVAILABLE");
        }
        await Invalidate(identity.UserId, ChangeAddress);
        var value = keys.CreateProtector("Banking.EmailChange.v1").Protect(input.Email);
        var raw = NewCredential(identity.UserId, ChangeAddress, TimeSpan.FromHours(24), value);
        mail.Queue(input.Email, "Confirm your new portal email", "Use this link to verify your new portal email.", "/verify-email", raw);
        await Record(http, "EMAIL_CHANGE_REQUESTED", identity.UserId);
        return Results.Accepted();
    }

    private async Task PasswordChanged(HttpContext http, PortalUser user)
    {
        await sessions.RevokeAsync(user.Id);
        await Invalidate(user.Id, ResetPassword, MfaChallenge, ChangeAddress);
        mail.Queue(user.Email!, "Your portal password was changed", "Your portal password was changed. Contact the support team if you did not request this change.");
        notifications.Queue(user.Id, "PASSWORD_CHANGED", "Password changed", "Your portal password was changed.");
        AuthSessions.Clear(http);
        await Record(http, "PASSWORD_CHANGED", user.Id);
    }

    private async Task<bool> PasswordAllowed(PortalUser user, string? password)
    {
        if (!IdentityInput.PasswordBounds(password))
        {
            return false;
        }
        foreach (var validator in users.PasswordValidators)
        {
            if (!(await validator.ValidateAsync(users, user, password)).Succeeded)
            {
                return false;
            }
        }
        return true;
    }

    private void QueueVerification(PortalUser user)
    {
        var raw = NewCredential(user.Id, VerifyAddress, TimeSpan.FromHours(24));
        mail.Queue(user.Email!, "Verify your portal email", "Use this link to verify your portal email.", "/verify-email", raw);
    }

    private string NewCredential(Guid userId, string purpose, TimeSpan duration, string? value = null)
    {
        var raw = AuthSessions.NewToken();
        db.CredentialTokens.Add(new CredentialToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Purpose = purpose,
            TokenHash = AuthSessions.Hash(raw),
            ProtectedValue = value,
            ExpiresAt = Now.Add(duration),
        });
        return raw;
    }

    private async Task<CredentialToken?> Find(string? raw, string purpose, string alternate, Guid? userId = null)
    {
        if (!IdentityInput.ValidToken(raw))
        {
            return null;
        }
        var hash = AuthSessions.Hash(raw!);
        return await db.CredentialTokens.SingleOrDefaultAsync(token => (token.Purpose == purpose || token.Purpose == alternate)
            && token.TokenHash == hash && token.UsedAt == null && token.ExpiresAt > Now && (userId == null || token.UserId == userId));
    }

    private async Task Invalidate(Guid userId, params string[] purposes) =>
        await db.CredentialTokens.Where(token => token.UserId == userId && purposes.Contains(token.Purpose) && token.UsedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(token => token.UsedAt, Now).SetProperty(token => token.ProtectedValue, (string?)null));

    private async Task<string> RoleOf(PortalUser user) => (await users.GetRolesAsync(user)).Single();

    private Task<bool> Recent(SessionIdentity identity) => sessions.HasRecentStepUp(identity);

    private async Task Failed(HttpContext http, PortalUser user, string action)
    {
        Ensure(await users.AccessFailedAsync(user));
        await Record(http, await users.IsLockedOutAsync(user) ? "ACCOUNT_LOCKED" : action, user.Id);
    }

    private Task Record(HttpContext http, string action, Guid? entityId, SessionIdentity? actor = null)
    {
        actor ??= SessionIdentity.From(http.User);
        return audit.AppendAsync(action, "IDENTITY", entityId, actor?.UserId, actor?.Role ?? "Anonymous",
            http.TraceIdentifier, http.Connection.RemoteIpAddress?.ToString());
    }

    private static IResult Error(int status, string code) => Results.Problem(statusCode: status,
        extensions: new Dictionary<string, object?> { ["code"] = code });

    private static IResult BadPassword() => Error(400, "PASSWORD_POLICY");

    private static IResult Invalid(ValidationResult validation) => Results.ValidationProblem(validation.Errors
        .GroupBy(error => error.PropertyName).ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage).ToArray()));

    private static void Ensure(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("Identity state update failed.");
        }
    }
}
