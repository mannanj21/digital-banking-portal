using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Banking.Api.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace Banking.Api.Modules.Identity;

internal sealed record AccessSigning(SymmetricSecurityKey Key)
{
    public const string Issuer = "banking-portal";
    public const string Audience = "banking-browser";
}

internal sealed record SessionIdentity(Guid UserId, Guid FamilyId, string Role)
{
    public static SessionIdentity? From(ClaimsPrincipal? principal) =>
        principal?.Identity?.IsAuthenticated == true &&
        Guid.TryParse(principal.FindFirstValue("sub"), out var user) &&
        Guid.TryParse(principal.FindFirstValue("sid"), out var family) &&
        principal.FindFirstValue("role") is { } role ? new(user, family, role) : null;
}

internal sealed class AuthSessions(PortalDbContext db, AccessSigning signing, TimeProvider clock)
{
    public const string AccessCookie = "__Host-banking-access";
    public const string RefreshCookie = "__Host-banking-refresh";
    public const string MfaCookie = "__Host-banking-mfa";
    public const string CsrfCookie = "__Host-banking-csrf";

    public static CookieOptions Cookie(DateTimeOffset? expires = null) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        Expires = expires,
        IsEssential = true,
    };

    public static string NewToken() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static readonly TimeSpan StepUpLifetime = TimeSpan.FromMinutes(10);

    public async Task<DateTimeOffset?> RecentStepUpExpiresAt(SessionIdentity identity)
    {
        var cutoff = clock.GetUtcNow() - StepUpLifetime;
        var confirmed = await db.SessionFamilies.Where(row => row.Id == identity.FamilyId && row.UserId == identity.UserId &&
                row.RevokedAt == null && row.StepUpAt > cutoff)
            .Select(row => row.StepUpAt).SingleOrDefaultAsync();
        return confirmed + StepUpLifetime;
    }

    public async Task<bool> HasRecentStepUp(SessionIdentity identity) => await RecentStepUpExpiresAt(identity) is not null;

    public async Task<bool> ValidateAsync(SessionIdentity identity, bool touch)
    {
        var now = clock.GetUtcNow();
        var family = await db.SessionFamilies.AsNoTracking().SingleOrDefaultAsync(row => row.Id == identity.FamilyId &&
            row.UserId == identity.UserId && row.Role == identity.Role);
        if (family is null || !family.IsUsable(now) ||
            !await db.Users.AnyAsync(user => user.Id == identity.UserId && user.IsActive && user.EmailConfirmed))
        {
            return false;
        }
        if (touch)
        {
            await db.SessionFamilies.Where(row => row.Id == family.Id && row.RevokedAt == null && row.LastSeenAt < now)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.LastSeenAt, now));
        }
        return true;
    }

    public void Start(HttpContext http, PortalUser user, string role)
    {
        var now = clock.GetUtcNow();
        var family = new SessionFamily
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Role = role,
            LastSeenAt = now,
            ExpiresAt = PortalRoles.IsStaff(role) ? now.AddHours(12) : now.AddDays(7),
        };
        db.SessionFamilies.Add(family);
        Issue(http, family, now);
        http.Response.Cookies.Delete(MfaCookie, Cookie());
    }

    public async Task<(SessionFamily? Family, bool Reused)> RotateAsync(HttpContext http)
    {
        var raw = http.Request.Cookies[RefreshCookie];
        if (raw is null || raw.Length != 43)
        {
            return (null, false);
        }
        var hash = Hash(raw);
        var old = await db.RefreshTokens.SingleOrDefaultAsync(row => row.TokenHash == hash);
        if (old is null)
        {
            return (null, false);
        }
        var family = await db.SessionFamilies.SingleAsync(row => row.Id == old.FamilyId);
        if (old.ReplacedBy is not null)
        {
            await RevokeAsync(family.UserId, family.Id);
            return (family, true);
        }
        var now = clock.GetUtcNow();
        if (!family.IsUsable(now) || old.RevokedAt is not null || old.ExpiresAt <= now ||
            !await db.Users.AnyAsync(user => user.Id == family.UserId && user.IsActive && user.EmailConfirmed))
        {
            return (null, false);
        }
        old.RevokedAt = now;
        old.ReplacedBy = Issue(http, family, now);
        family.LastSeenAt = now;
        return (family, false);
    }

    public async Task RevokeAsync(Guid userId, Guid? familyId = null)
    {
        var now = clock.GetUtcNow();
        await db.SessionFamilies.Where(row => row.UserId == userId && (familyId == null || row.Id == familyId) && row.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.RevokedAt, now));
        await db.RefreshTokens.Where(row => row.UserId == userId && (familyId == null || row.FamilyId == familyId) && row.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.RevokedAt, now));
    }

    public static void Clear(HttpContext http)
    {
        foreach (var name in new[] { AccessCookie, RefreshCookie, MfaCookie, CsrfCookie })
        {
            http.Response.Cookies.Delete(name, Cookie());
        }
    }

    private Guid Issue(HttpContext http, SessionFamily family, DateTimeOffset now)
    {
        var raw = NewToken();
        var token = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = family.UserId,
            FamilyId = family.Id,
            TokenHash = Hash(raw),
            ExpiresAt = family.ExpiresAt,
            CreatedIp = http.Connection.RemoteIpAddress?.ToString(),
            UserAgent = string.Concat(http.Request.Headers.UserAgent.ToString().Take(255)),
        };
        db.RefreshTokens.Add(token);
        var accessExpires = new DateTimeOffset(Math.Min(now.AddMinutes(10).Ticks, family.ExpiresAt.Ticks), TimeSpan.Zero);
        var jwt = new JwtSecurityToken(AccessSigning.Issuer, AccessSigning.Audience,
            [new("sub", family.UserId.ToString()), new("sid", family.Id.ToString()), new("role", family.Role)],
            now.UtcDateTime, accessExpires.UtcDateTime, new SigningCredentials(signing.Key, SecurityAlgorithms.HmacSha256));
        http.Response.Cookies.Append(AccessCookie, new JwtSecurityTokenHandler().WriteToken(jwt), Cookie(accessExpires));
        http.Response.Cookies.Append(RefreshCookie, raw, Cookie(family.ExpiresAt));
        http.Response.Cookies.Delete(CsrfCookie, Cookie());
        return token.Id;
    }
}
