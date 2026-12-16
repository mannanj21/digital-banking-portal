using System.Net;
using Banking.Api.Foundation;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Banking.Api.Tests;

public sealed class EvaluatorAccessTests
{
    private const string CookieName = "__Host-banking-evaluator";
    private const string VerifiedHeader = "X-Portal-Evaluator-Verified";
    private static readonly IPAddress Proxy = IPAddress.Parse("10.253.240.2");
    private readonly EphemeralDataProtectionProvider keys = new();

    [Fact]
    public async Task OneVerifiedVisitAdmitsPagesAndApiRequestsWithoutBasicAuthorization()
    {
        var gate = Gate();
        var initial = Request("/verify-email", "?from=mail&flow=customer");
        await gate.InvokeAsync(initial);
        var redirect = initial.Response.Headers.Location.ToString();
        Assert.StartsWith("/_evaluator/access?return=", redirect);
        Assert.DoesNotContain("#", redirect);

        var access = Request("/_evaluator/access", redirect[redirect.IndexOf('?')..]);
        access.Request.Headers[VerifiedHeader] = "1";
        access.Request.Headers["X-Forwarded-Proto"] = "https";
        await gate.InvokeAsync(access);
        Assert.Equal("/verify-email?from=mail&flow=customer", access.Response.Headers.Location.ToString());
        var cookie = Assert.Single(access.Response.Headers.SetCookie)!;
        Assert.StartsWith(CookieName + "=", cookie);
        Assert.Contains("path=/", cookie);
        Assert.Contains("secure", cookie);
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=lax", cookie);
        Assert.Contains("max-age=604800", cookie);

        foreach (var route in new[] { "/", "/products", "/applications", "/assets/app.js", "/api/v1/auth/me" })
        {
            var page = Request(route);
            page.Request.Headers.Cookie = cookie.Split(';', 2)[0];
            await gate.InvokeAsync(page);
            Assert.Equal(StatusCodes.Status204NoContent, page.Response.StatusCode);
            Assert.False(page.Response.Headers.ContainsKey("WWW-Authenticate"));
        }
    }

    [Fact]
    public async Task SpoofedIssuanceHeadersAndUnverifiedRequestsCannotMintACookie()
    {
        var gate = Gate();
        var direct = Request("/_evaluator/access");
        direct.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.20");
        direct.Request.Headers[VerifiedHeader] = "1";
        direct.Request.Headers["X-Forwarded-Proto"] = "https";
        await gate.InvokeAsync(direct);
        Assert.Equal(StatusCodes.Status404NotFound, direct.Response.StatusCode);
        Assert.False(direct.Response.Headers.ContainsKey("Set-Cookie"));

        var unverified = Request("/_evaluator/access");
        unverified.Request.Headers["X-Forwarded-Proto"] = "https";
        await gate.InvokeAsync(unverified);
        Assert.Equal(StatusCodes.Status404NotFound, unverified.Response.StatusCode);
        Assert.False(unverified.Response.Headers.ContainsKey("Set-Cookie"));
    }

    [Fact]
    public async Task InvalidAndExpiredCookiesLeaveApiProtectedWithoutAChallenge()
    {
        var gate = Gate();
        var expired = keys.CreateProtector("Banking.EvaluatorAccess.v1").ToTimeLimitedDataProtector()
            .Protect("evaluator", DateTimeOffset.UtcNow.AddSeconds(-1));
        foreach (var value in new[] { expired, "bad!cookie", "" })
        {
            var request = Request("/api/v1/applications");
            request.Request.Headers.Cookie = $"{CookieName}={value}";
            await gate.InvokeAsync(request);
            Assert.Equal(StatusCodes.Status401Unauthorized, request.Response.StatusCode);
            Assert.False(request.Response.Headers.ContainsKey("WWW-Authenticate"));
            request.Response.Body.Position = 0;
            Assert.Contains("EVALUATOR_ACCESS_REQUIRED", await new StreamReader(request.Response.Body).ReadToEndAsync());
        }
    }

    [Theory]
    [InlineData("//example.test")]
    [InlineData("/\\example.test")]
    [InlineData("/_evaluator/access")]
    [InlineData("https://example.test")]
    public async Task OnlyLocalPathsAreAllowedAfterAdmission(string target)
    {
        var context = Request("/_evaluator/access", QueryString.Create("return", target).Value!);
        context.Request.Headers[VerifiedHeader] = "1";
        context.Request.Headers["X-Forwarded-Proto"] = "https";
        await Gate().InvokeAsync(context);
        Assert.Equal("/", context.Response.Headers.Location.ToString());
    }

    private EvaluatorAccess Gate() => new(context =>
    {
        context.Response.StatusCode = StatusCodes.Status204NoContent;
        return Task.CompletedTask;
    }, keys, Proxy);

    private static DefaultHttpContext Request(string path, string query = "")
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = Proxy;
        context.Request.Method = "GET";
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query);
        context.Response.Body = new MemoryStream();
        return context;
    }
}
