using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace Banking.Api.Foundation;

internal sealed class EvaluatorAccess(
    RequestDelegate next, IDataProtectionProvider dataProtection, IPAddress proxyAddress)
{
    private const string AccessPath = "/_evaluator/access";
    private const string CookieName = "__Host-banking-evaluator";
    private const string VerifiedHeader = "X-Portal-Evaluator-Verified";
    private const string Admission = "evaluator";
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    private readonly ITimeLimitedDataProtector session =
        dataProtection.CreateProtector("Banking.EvaluatorAccess.v1").ToTimeLimitedDataProtector();

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        var path = request.Path;
        var peer = context.Connection.RemoteIpAddress;

        if (path == "/api/v1/health" && peer is not null && IPAddress.IsLoopback(peer))
        {
            await next(context);
            return;
        }

        if (path == AccessPath)
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!HttpMethods.IsGet(request.Method) || !SameAddress(peer, proxyAddress)
                || request.Headers[VerifiedHeader] != "1" || request.Headers["X-Forwarded-Proto"] != "https")
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            context.Response.Cookies.Append(CookieName, session.Protect(Admission, Lifetime), new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                MaxAge = Lifetime,
            });
            context.Response.Redirect(ReturnPath(request.Query["return"]));
            return;
        }

        if (request.Cookies.TryGetValue(CookieName, out var cookie) && HasAdmission(cookie))
        {
            await next(context);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        if (path.StartsWithSegments("/api") || !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { code = "EVALUATOR_ACCESS_REQUIRED" }, context.RequestAborted);
            return;
        }

        // Omitting a fragment lets the browser preserve the token fragment from an email link.
        context.Response.Redirect(QueryHelpers.AddQueryString(AccessPath, "return", path + request.QueryString));
    }

    private bool HasAdmission(string cookie)
    {
        try
        {
            return session.Unprotect(cookie) == Admission;
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            return false;
        }
    }

    private static bool SameAddress(IPAddress? left, IPAddress right)
    {
        if (left?.IsIPv4MappedToIPv6 == true)
            left = left.MapToIPv4();
        if (right.IsIPv4MappedToIPv6)
            right = right.MapToIPv4();
        return right.Equals(left);
    }

    private static string ReturnPath(string? target)
    {
        if (string.IsNullOrEmpty(target) || target[0] != '/' ||
            (target.Length > 1 && target[1] is '/' or '\\') ||
            target.Contains('\\') || target.Any(char.IsControl) ||
            target.StartsWith(AccessPath, StringComparison.OrdinalIgnoreCase))
            return "/";
        return target;
    }
}
