using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Banking.Api.Foundation;

internal sealed class RequestTelemetry(RequestDelegate next, ILogger<RequestTelemetry> logger, IConfiguration configuration)
{
    public const string SourceName = "Banking.Api";
    private static readonly ActivitySource ActivitySource = new(SourceName);
    private static readonly Meter Meter = new(SourceName);
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("banking.http.duration", "s");
    private readonly string storageOrigin = GetStorageOrigin(configuration["Storage:PublicEndpoint"]);

    public async Task InvokeAsync(HttpContext context)
    {
        context.TraceIdentifier = Guid.NewGuid().ToString("N");
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["X-Correlation-Id"] = context.TraceIdentifier;
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers.ContentSecurityPolicy =
                $"default-src 'self'; base-uri 'none'; object-src 'none'; frame-ancestors 'none'; form-action 'self'; connect-src 'self'{storageOrigin}";
            return Task.CompletedTask;
        });

        var started = Stopwatch.GetTimestamp();
        using var activity = ActivitySource.StartActivity("portal.request");
        try
        {
            await next(context);
        }
        finally
        {
            var endpoint = context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? "unmatched";
            var elapsed = Stopwatch.GetElapsedTime(started);
            activity?.SetTag("portal.endpoint", endpoint);
            activity?.SetTag("http.response.status_code", context.Response.StatusCode);
            Duration.Record(elapsed.TotalSeconds, new KeyValuePair<string, object?>("portal.endpoint", endpoint));
            logger.LogInformation("Request {CorrelationId} {Endpoint} returned {StatusCode} in {ElapsedMs:F1} ms",
                context.TraceIdentifier, endpoint, context.Response.StatusCode, elapsed.TotalMilliseconds);
        }
    }

    private static string GetStorageOrigin(string? endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) &&
        string.IsNullOrEmpty(uri.UserInfo) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
        ? $" {uri.GetLeftPart(UriPartial.Authority)}" : "";
}
