using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Banking.Api.Foundation;

internal sealed class PostgresReadinessCheck(PortalDbContext database) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        var applied = await database.Database.GetAppliedMigrationsAsync(cancellationToken);
        return applied.SequenceEqual(database.Database.GetMigrations(), StringComparer.Ordinal)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy();
    }
}

internal sealed record HealthStatusResponse(string Status);

internal static class HealthEndpoints
{
    public static async Task<IResult> GetReadinessAsync(
        HttpContext context, HealthCheckService healthChecks, CancellationToken cancellationToken)
    {
        var report = await healthChecks.CheckHealthAsync(check => check.Tags.Contains("ready"), cancellationToken);
        return Respond(context, report.Status == HealthStatus.Healthy);
    }

    public static IResult GetLiveness(HttpContext context) => Respond(context, healthy: true);

    private static IResult Respond(HttpContext context, bool healthy)
    {
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new HealthStatusResponse(healthy ? "healthy" : "unavailable"),
            statusCode: healthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
    }
}
