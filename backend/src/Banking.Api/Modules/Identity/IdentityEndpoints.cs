using Banking.Api.Modules.Audit;
using Banking.Api.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Mvc;

namespace Banking.Api.Modules.Identity;

internal static class IdentityEndpoints
{
    public static void MapPortalIdentity(this WebApplication app)
    {
        var auth = app.MapGroup("/api/v1/auth").WithTags("Authentication");
        auth.MapGet("/csrf", (HttpContext http, IAntiforgery antiforgery) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new CsrfResponse(antiforgery.GetAndStoreTokens(http).RequestToken!));
        }).WithName("CsrfBootstrap").Produces<CsrfResponse>();
        auth.MapGet("/me", (HttpContext http, IdentityWorkflows flow) => flow.Me(http))
            .RequireAuthorization().WithName("CurrentSession").Produces<CurrentSession>();

        var writes = auth.MapGroup("").AddEndpointFilter<IdentityMutationFilter>();
        writes.MapPost("/register", (HttpContext http, RegisterRequest input, IdentityWorkflows flow) => flow.Register(http, input))
            .WithName("RegisterCustomer").RequireRateLimiting("register").Produces(202);
        writes.MapPost("/verify-email", (HttpContext http, TokenRequest input, IdentityWorkflows flow) => flow.VerifyEmail(http, input))
            .WithName("VerifyEmail").RequireRateLimiting("recovery").Produces(204);
        writes.MapPost("/login", (HttpContext http, LoginRequest input, IdentityWorkflows flow) => flow.Login(http, input))
            .WithName("Login").RequireRateLimiting("login").Produces<AuthenticationState>();
        writes.MapPost("/refresh", (HttpContext http, IdentityWorkflows flow) => flow.Refresh(http))
            .WithName("RefreshSession").RequireRateLimiting("credentials").Produces<AuthenticationState>();
        writes.MapPost("/forgot-password", (HttpContext http, EmailRequest input, IdentityWorkflows flow) => flow.Forgot(http, input))
            .WithName("ForgotPassword").RequireRateLimiting("recovery").Produces(202);
        writes.MapPost("/reset-password", (HttpContext http, TokenPasswordRequest input, IdentityWorkflows flow) => flow.Reset(http, input))
            .WithName("ResetPassword").RequireRateLimiting("recovery").Produces(204);
        writes.MapPost("/accept-invite", (HttpContext http, TokenPasswordRequest input, IdentityWorkflows flow) => flow.AcceptInvite(http, input))
            .WithName("AcceptStaffInvite").RequireRateLimiting("credentials").Produces<AuthenticationState>();
        writes.MapPost("/mfa/setup", (HttpContext http, IdentityWorkflows flow) => flow.SetupMfa(http))
            .WithName("SetupMfa").RequireRateLimiting("mfa").Produces<MfaSetupResponse>();
        writes.MapPost("/mfa/verify", (HttpContext http, CodeRequest input, IdentityWorkflows flow) => flow.VerifyMfa(http, input))
            .WithName("VerifyMfa").RequireRateLimiting("mfa").Produces<AuthenticationState>();
        writes.MapPost("/mfa/recovery", (HttpContext http, CodeRequest input, IdentityWorkflows flow) => flow.RecoverMfa(http, input))
            .WithName("RecoverMfa").RequireRateLimiting("mfa").Produces<AuthenticationState>();
        writes.MapPost("/mfa/disable", (HttpContext http, IdentityWorkflows flow) => flow.DisableMfa(http))
            .WithName("DisableMfa").RequireAuthorization(policy => policy.RequireRole(PortalRoles.Customer)).Produces(204);

        var authenticated = writes.MapGroup("").RequireAuthorization();
        authenticated.MapPost("/logout", (HttpContext http, IdentityWorkflows flow) => flow.Logout(http, false))
            .WithName("Logout").Produces(204);
        authenticated.MapPost("/logout-all", (HttpContext http, IdentityWorkflows flow) => flow.Logout(http, true))
            .WithName("LogoutAll").Produces(204);
        authenticated.MapPost("/step-up", (HttpContext http, StepUpRequest input, IdentityWorkflows flow) => flow.StepUp(http, input))
            .WithName("StepUp").RequireRateLimiting("credentials").Produces(204);
        authenticated.MapPost("/change-password", (HttpContext http, PasswordChangeRequest input, IdentityWorkflows flow) => flow.ChangePassword(http, input))
            .WithName("ChangePassword").RequireRateLimiting("credentials").Produces(204);
        authenticated.MapPost("/change-email", (HttpContext http, EmailRequest input, IdentityWorkflows flow) => flow.ChangeEmail(http, input))
            .WithName("ChangeEmail").RequireRateLimiting("recovery").Produces(202);

        var admin = app.MapGroup("/api/v1/admin").WithTags("Administration").RequireAuthorization(policy => policy.RequireRole(PortalRoles.Admin));
        admin.MapGet("/staff", (HttpContext http, int? page, int? pageSize, IdentityWorkflows flow) => flow.Staff(http, page, pageSize))
            .WithName("ListStaff").Produces<StaffSummary[]>();
        admin.MapGet("/audit-logs", (HttpContext http, int? page, int? pageSize, IdentityWorkflows flow) => flow.AuditLog(http, page, pageSize))
            .WithName("ListAudit").Produces<AuditSummary[]>();
        var adminWrites = admin.MapGroup("").AddEndpointFilter<IdentityMutationFilter>();
        adminWrites.MapPost("/staff", (HttpContext http, StaffInviteRequest input, IdentityWorkflows flow) => flow.Invite(http, input))
            .WithName("InviteStaff").Produces(202);
        adminWrites.MapPost("/staff/{id:guid}/deactivate", (HttpContext http, Guid id, IdentityWorkflows flow) => flow.StaffSecurity(http, id, true))
            .WithName("DeactivateStaff").Produces(204);
        adminWrites.MapPost("/staff/{id:guid}/reset-mfa", (HttpContext http, Guid id, IdentityWorkflows flow) => flow.StaffSecurity(http, id, false))
            .WithName("ResetStaffMfa").Produces(204);
    }

    private sealed record CsrfResponse(string Token);
}

internal sealed class AuditAuthorizationHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler handler = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if (result.Forbidden && SessionIdentity.From(context.User) is { } actor)
        {
            var db = context.RequestServices.GetRequiredService<PortalDbContext>();
            var audit = context.RequestServices.GetRequiredService<IAuditTrail>();
            await using var transaction = await db.Database.BeginTransactionAsync(context.RequestAborted);
            await audit.AppendAsync("AUTHORIZATION_DENIED", "IDENTITY", null, actor.UserId, actor.Role,
                context.TraceIdentifier, context.Connection.RemoteIpAddress?.ToString());
            await transaction.CommitAsync(context.RequestAborted);
        }
        await handler.HandleAsync(next, context, policy, result);
    }
}
