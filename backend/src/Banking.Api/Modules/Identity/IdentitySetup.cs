using System.Globalization;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Banking.Api.Modules.Audit;
using Banking.Api.Modules.Notifications;
using Banking.Api.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace Banking.Api.Modules.Identity;

internal static class IdentitySetup
{
    public static void AddPortalIdentity(this WebApplicationBuilder builder, bool commandsOnly)
    {
        var services = builder.Services;
        var config = builder.Configuration;
        services.AddSingleton(TimeProvider.System);
        var protection = services.AddDataProtection().SetApplicationName("BankingPortal");
        if (config["Security:KeyDirectory"] is { Length: > 0 } path)
        {
            protection.PersistKeysToFileSystem(new DirectoryInfo(path));
        }
        var configuredKey = config["Security:SigningKey"];
        var key = configuredKey is null && (commandsOnly || builder.Environment.IsDevelopment())
            ? RandomNumberGenerator.GetBytes(32)
            : Convert.FromHexString(configuredKey ?? throw new InvalidOperationException("An access signing key is required."));
        if (key.Length < 32)
        {
            throw new InvalidOperationException("The access signing key must contain at least 32 bytes.");
        }
        var signing = new AccessSigning(new SymmetricSecurityKey(key));
        services.AddSingleton(signing);

        services.AddIdentityCore<PortalUser>(options =>
        {
            options.User.RequireUniqueEmail = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            options.Password.RequiredLength = 12;
            options.Password.RequireDigit = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Password.RequiredUniqueChars = 1;
        }).AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<PortalDbContext>().AddDefaultTokenProviders()
            .AddUserStore<ProtectedIdentityStore>().AddPasswordValidator<CommonPasswordValidator>();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = AccessSigning.Issuer,
                ValidAudience = AccessSigning.Audience,
                IssuerSigningKey = signing.Key,
                ValidateIssuerSigningKey = true,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero,
                RoleClaimType = "role",
                NameClaimType = "sub",
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    context.Token = context.Request.Cookies[AuthSessions.AccessCookie];
                    if (context.Token is null)
                    {
                        context.NoResult();
                    }
                    return Task.CompletedTask;
                },
                OnTokenValidated = async context =>
                {
                    var sessions = context.HttpContext.RequestServices.GetRequiredService<AuthSessions>();
                    if (SessionIdentity.From(context.Principal) is not { } identity ||
                        !await sessions.ValidateAsync(identity, touch: context.Request.Path != "/api/v1/auth/csrf"))
                    {
                        context.Fail("Session unavailable.");
                    }
                },
            };
        });
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, AuditAuthorizationHandler>();
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-Token";
            options.SuppressReadingTokenFromFormBody = true;
            options.Cookie.Name = AuthSessions.CsrfCookie;
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
        });

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay))
                {
                    context.HttpContext.Response.Headers.RetryAfter = Math.Max(1, Math.Ceiling(delay.TotalSeconds))
                        .ToString(CultureInfo.InvariantCulture);
                }
                return ValueTask.CompletedTask;
            };
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "local",
                    _ => Window(180)));
            foreach (var (policy, limit) in new[]
            {
                ("login", 20), ("credentials", 24), ("register", 6), ("recovery", 10), ("mfa", 18), ("document-upload", 24),
                ("review-sensitive", 30),
            })
            {
                options.AddPolicy(policy, context => RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => Window(limit)));
            }
        });

        services.AddScoped<AuthSessions>();
        services.AddScoped<ICustomerIdentity, CustomerIdentity>();
        services.AddScoped<IdentityWorkflows>();
        services.AddScoped<IAuditTrail, AuditTrail>();
        services.AddScoped<ISecurityMail, SecurityMail>();
        services.AddHostedService<AuditVerifier>();
        var mailTransport = config["Mail:Transport"] ?? "Smtp";
        switch (mailTransport)
        {
            case "Smtp":
                services.AddSingleton<IEmailSender, SmtpEmailSender>();
                break;
            case "Ses":
                SesEmailSender.AddSender(services, config);
                break;
            default:
                throw new InvalidOperationException("Unsupported mail transport.");
        }
        if (mailTransport == "Ses" || config["Smtp:Host"] is not null)
        {
            services.AddHostedService<SecurityEmailDispatcher>();
        }
    }

    public static void UsePortalIdentity(this WebApplication app)
    {
        app.UseRateLimiter();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            // The local browser treats localhost as a secure context. The Compose listener binds to loopback.
            var request = context.Request;
            if (app.Environment.IsDevelopment() && request.Host.Host == "localhost" && !request.IsHttps &&
                Uri.TryCreate(app.Configuration["Portal:Origin"], UriKind.Absolute, out var local) && local.IsLoopback)
            {
                request.Scheme = Uri.UriSchemeHttps;
            }
            if (context.Request.Path.StartsWithSegments("/api/v1") &&
                !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) &&
                !HttpMethods.IsOptions(context.Request.Method))
            {
                var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
                try
                {
                    await antiforgery.ValidateRequestAsync(context);
                }
                catch (AntiforgeryValidationException)
                {
                    await Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { ["code"] = "CSRF_INVALID" })
                        .ExecuteAsync(context);
                    return;
                }
            }
            await next(context);
        });
        app.UseAuthorization();
    }

    private static FixedWindowRateLimiterOptions Window(int limit) => new()
    {
        PermitLimit = limit,
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
    };
}

internal sealed class ProtectedIdentityStore(PortalDbContext db, IDataProtectionProvider provider)
    : UserStore<PortalUser, IdentityRole<Guid>, PortalDbContext, Guid>(db)
{
    private readonly IDataProtector protector = provider.CreateProtector("Banking.Authenticator.v1");

    public override Task SetAuthenticatorKeyAsync(PortalUser user, string key, CancellationToken cancellationToken) =>
        base.SetAuthenticatorKeyAsync(user, protector.Protect(key), cancellationToken);

    public override async Task<string?> GetAuthenticatorKeyAsync(PortalUser user, CancellationToken cancellationToken)
    {
        var encrypted = await base.GetAuthenticatorKeyAsync(user, cancellationToken);
        return encrypted is null ? null : protector.Unprotect(encrypted);
    }
}

internal sealed class CommonPasswordValidator : IPasswordValidator<PortalUser>
{
    private static readonly string[] BlockedStarts =
    ["password", "qwerty", "123456", "012345", "111111", "123123", "welcome", "letmein", "admin123", "changeme",
        "iloveyou", "abc123", "passw0rd", "monkey123", "dragon123", "trustno1", "banking123", "demo123", "test123"];

    public Task<IdentityResult> ValidateAsync(UserManager<PortalUser> manager, PortalUser user, string? password)
    {
        var normalized = string.Concat((password ?? "").Where(char.IsLetterOrDigit)).ToLowerInvariant();
        var valid = normalized.Distinct().Count() >= 4 && !BlockedStarts.Any(prefix => normalized.StartsWith(prefix, StringComparison.Ordinal));
        return Task.FromResult(valid ? IdentityResult.Success : IdentityResult.Failed(new IdentityError
        {
            Code = "COMMON_PASSWORD",
            Description = "Choose a less common password.",
        }));
    }
}

internal sealed class IdentityMutationFilter(PortalDbContext db, AuthSessions sessions) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        await using var transaction = await db.Database.BeginTransactionAsync(http.RequestAborted);
        // The restricted demo serializes credential changes and audit appends in the same transaction.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(91824001)", http.RequestAborted);
        if (SessionIdentity.From(http.User) is { } identity && !await sessions.ValidateAsync(identity, touch: false))
        {
            return Results.Unauthorized();
        }
        var result = await next(context);
        await db.SaveChangesAsync(http.RequestAborted);
        await transaction.CommitAsync(http.RequestAborted);
        return result;
    }
}
