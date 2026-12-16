using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Identity;

internal sealed partial class IdentityWorkflows
{
    public async Task<IResult> SetupMfa(HttpContext http)
    {
        var (user, challenge) = await MfaSubject(http);
        if (user is null)
        {
            return Error(401, "MFA_CHALLENGE_REQUIRED");
        }
        if (user.TwoFactorEnabled)
        {
            return Error(409, "MFA_ALREADY_ENABLED");
        }
        if (challenge is null && !await Recent(SessionIdentity.From(http.User)!))
        {
            return Error(403, "STEP_UP_REQUIRED");
        }
        Ensure(await users.ResetAuthenticatorKeyAsync(user));
        var key = (await users.GetAuthenticatorKeyAsync(user))!;
        var label = Uri.EscapeDataString($"Banking Portal:{user.Email}");
        await Record(http, "MFA_SETUP_STARTED", user.Id);
        return Results.Ok(new MfaSetupResponse(key, $"otpauth://totp/{label}?secret={key}&issuer=Banking%20Portal&digits=6&period=30"));
    }

    public async Task<IResult> VerifyMfa(HttpContext http, CodeRequest input)
    {
        var (user, challenge) = await MfaSubject(http);
        if (user is null)
        {
            return Error(401, "MFA_CHALLENGE_REQUIRED");
        }
        var enrolling = !user.TwoFactorEnabled;
        if (challenge is null && (!enrolling || !await Recent(SessionIdentity.From(http.User)!)))
        {
            return Error(403, "STEP_UP_REQUIRED");
        }
        if (!await VerifyTotp(user, input.Code))
        {
            await Failed(http, user, "MFA_FAILED");
            return Error(401, "MFA_INVALID");
        }

        string[]? recovery = null;
        var role = await RoleOf(user);
        if (enrolling)
        {
            Ensure(await users.SetTwoFactorEnabledAsync(user, true));
            await Invalidate(user.Id, RecoveryCode, MfaChallenge);
            await sessions.RevokeAsync(user.Id);
            recovery = Enumerable.Range(0, 8).Select(_ => NewCredential(user.Id, RecoveryCode, TimeSpan.FromDays(3650))).ToArray();
            mail.Queue(user.Email!, "Authenticator enabled", "An authenticator was enabled for your portal account.");
            notifications.Queue(user.Id, "MFA_ENABLED", "Authenticator enabled", "An authenticator was enabled for your portal account.");
            await Record(http, "MFA_ENABLED", user.Id, new SessionIdentity(user.Id, Guid.Empty, role));
        }
        if (challenge is not null)
        {
            challenge.UsedAt = Now;
        }
        Ensure(await users.ResetAccessFailedCountAsync(user));
        sessions.Start(http, user, role);
        await Record(http, "MFA_SUCCEEDED", user.Id, new SessionIdentity(user.Id, Guid.Empty, role));
        await Record(http, "LOGIN_SUCCEEDED", user.Id, new SessionIdentity(user.Id, Guid.Empty, role));
        return Results.Ok(new AuthenticationState("authenticated", role, recovery));
    }

    public async Task<IResult> RecoverMfa(HttpContext http, CodeRequest input)
    {
        var (user, challenge) = await MfaSubject(http);
        if (challenge is null || user is not { TwoFactorEnabled: true })
        {
            return Error(401, "MFA_CHALLENGE_REQUIRED");
        }
        var recovery = await Find(input.Code, RecoveryCode, RecoveryCode, user.Id);
        if (recovery is null)
        {
            await Failed(http, user, "MFA_RECOVERY_FAILED");
            return Error(401, "MFA_INVALID");
        }
        recovery.UsedAt = Now;
        challenge.UsedAt = Now;
        Ensure(await users.ResetAccessFailedCountAsync(user));
        var role = await RoleOf(user);
        sessions.Start(http, user, role);
        mail.Queue(user.Email!, "A recovery code was used", "A recovery code was used to sign in to your portal account.");
        await Record(http, "MFA_RECOVERY_USED", user.Id, new SessionIdentity(user.Id, Guid.Empty, role));
        await Record(http, "LOGIN_SUCCEEDED", user.Id, new SessionIdentity(user.Id, Guid.Empty, role));
        return Results.Ok(new AuthenticationState("authenticated", role));
    }

    public async Task<IResult> DisableMfa(HttpContext http)
    {
        var identity = SessionIdentity.From(http.User)!;
        if (!await Recent(identity))
        {
            return Error(403, "STEP_UP_REQUIRED");
        }
        var user = (await users.FindByIdAsync(identity.UserId.ToString()))!;
        if (!user.TwoFactorEnabled)
        {
            return Results.NoContent();
        }
        await ClearMfa(user);
        AuthSessions.Clear(http);
        mail.Queue(user.Email!, "Authenticator disabled", "The authenticator for your portal account was disabled.");
        notifications.Queue(user.Id, "MFA_DISABLED", "Authenticator disabled", "The authenticator for your portal account was disabled.");
        await Record(http, "MFA_DISABLED", user.Id);
        return Results.NoContent();
    }

    private IResult Challenge(HttpContext http, PortalUser user)
    {
        var raw = NewCredential(user.Id, MfaChallenge, TimeSpan.FromMinutes(5));
        AuthSessions.Clear(http);
        http.Response.Cookies.Append(AuthSessions.MfaCookie, raw, AuthSessions.Cookie(Now.AddMinutes(5)));
        return Results.Ok(new AuthenticationState(user.TwoFactorEnabled ? "mfa_required" : "mfa_enrollment_required"));
    }

    private async Task<(PortalUser?, CredentialToken?)> MfaSubject(HttpContext http)
    {
        var identity = SessionIdentity.From(http.User);
        var challenge = await Find(http.Request.Cookies[AuthSessions.MfaCookie], MfaChallenge, MfaChallenge, identity?.UserId);
        var id = challenge?.UserId ?? identity?.UserId;
        if (id is null || await users.FindByIdAsync(id.Value.ToString()) is not { IsActive: true, EmailConfirmed: true } user ||
            await users.IsLockedOutAsync(user))
        {
            return (null, null);
        }
        return (user, challenge);
    }

    private async Task<bool> VerifyTotp(PortalUser user, string? value)
    {
        if (!IdentityInput.ValidCode(value) || await users.GetAuthenticatorKeyAsync(user) is not { } key ||
            !await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, value!))
        {
            return false;
        }
        var hash = AuthSessions.Hash(key + ":" + value);
        if (await db.CredentialTokens.AnyAsync(token => token.UserId == user.Id && token.Purpose == TotpReplay &&
            token.TokenHash == hash && token.ExpiresAt > Now))
        {
            return false;
        }
        db.CredentialTokens.Add(new CredentialToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Purpose = TotpReplay,
            TokenHash = hash,
            ExpiresAt = Now.AddMinutes(3),
        });
        return true;
    }

    private async Task ClearMfa(PortalUser user)
    {
        Ensure(await users.SetTwoFactorEnabledAsync(user, false));
        Ensure(await users.ResetAuthenticatorKeyAsync(user));
        await Invalidate(user.Id, RecoveryCode, MfaChallenge);
        await sessions.RevokeAsync(user.Id);
    }
}
