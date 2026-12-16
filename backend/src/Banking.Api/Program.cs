using System.Net;
using Banking.Api.Foundation;
using Banking.Api.Modules.AiAssistant;
using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Documents;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Notifications;
using Banking.Api.Modules.Products;
using Banking.Api.Modules.Profiles;
using Banking.Api.Modules.Tickets;
using Banking.Api.Persistence;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Formatting.Compact;

var migrate = args is ["--migrate"];
var seedAdmin = args is ["--seed-admin"];
var evaluate = args is ["--evaluate-assistant"];
var builder = WebApplication.CreateBuilder(migrate || seedAdmin || evaluate ? [] : args);
builder.AddPortalIdentity(migrate || seedAdmin || evaluate);
var proxyAddress = builder.Configuration["Portal:ProxyAddress"];
IPAddress? trustedProxy = null;
if (proxyAddress is not null)
{
    if (!IPAddress.TryParse(proxyAddress, out var address))
        throw new InvalidOperationException("The portal proxy address must be an IP address.");
    trustedProxy = address;
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        options.KnownProxies.Add(address);
    });
}

builder.Host.UseSerilog((_, configuration) => configuration
    .Filter.ByIncludingOnly(logEvent => logEvent.Properties.TryGetValue("SourceContext", out var source)
        && source is Serilog.Events.ScalarValue { Value: string name }
        && name.StartsWith("Banking.Api.", StringComparison.Ordinal))
    .Enrich.With<PortalLogFields>()
    .WriteTo.Console(new RenderedCompactJsonFormatter()));

builder.Services.AddDbContext<PortalDbContext>(options => options.UseNpgsql(
    DatabaseConfiguration.GetConnectionString(builder.Configuration), postgres => postgres.CommandTimeout(5)));
builder.Services.AddHealthChecks().AddCheck<PostgresReadinessCheck>("postgres", tags: ["ready"]);
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
{
    context.ProblemDetails.Extensions.TryAdd("code", context.ProblemDetails.Status == 500
        ? "INTERNAL_ERROR"
        : $"HTTP_{context.ProblemDetails.Status}");
    context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.TraceIdentifier;
});
builder.Services.AddOpenApi("v1");
builder.Services.AddSingleton<PanProtection>();
builder.Services.AddScoped<ProfileValidator>();
builder.Services.AddScoped<ProfileWorkflows>();
builder.Services.AddScoped<ProductCatalogue>();
builder.Services.AddScoped<IProductDefinitions>(services => services.GetRequiredService<ProductCatalogue>());
builder.Services.AddScoped<IApplicationProfiles, ApplicationProfiles>();
builder.Services.AddScoped<DocumentApplications>();
builder.Services.AddScoped<IDocumentApplications>(services => services.GetRequiredService<DocumentApplications>());
builder.Services.AddScoped<IReviewDocumentApplications>(services => services.GetRequiredService<DocumentApplications>());
builder.Services.AddScoped<IApplicationDocuments, ApplicationDocuments>();
builder.Services.AddScoped<ApplicationNotifications>();
builder.Services.AddScoped<IApplicationNotifications>(services => services.GetRequiredService<ApplicationNotifications>());
builder.Services.AddScoped<ISecurityNotifications>(services => services.GetRequiredService<ApplicationNotifications>());
builder.Services.AddScoped<ITicketNotifications>(services => services.GetRequiredService<ApplicationNotifications>());
builder.Services.AddScoped<IStaffDirectory, StaffDirectory>();
builder.Services.AddScoped<ISupportApplications, SupportApplicationQueries>();
builder.Services.AddScoped<TicketReads>();
builder.Services.AddScoped<TicketRecords>();
builder.Services.AddScoped<TicketWorkflows>();
builder.Services.AddScoped<TicketEscalations>();
builder.Services.AddScoped<TicketMaintenance>();
builder.Services.AddScoped<ITicketReassignment>(services => services.GetRequiredService<TicketMaintenance>());
builder.Services.AddAssistant(builder.Configuration);
builder.Services.AddHostedService<TicketWorker>();
builder.Services.AddHostedService<ApplicationDeadlineWorker>();
builder.Services.AddHostedService<OutboxCleanup>();
builder.Services.AddScoped<ApplicationWorkflows>();
builder.Services.AddScoped<ApplicationRecords>();
builder.Services.AddScoped<ReviewerWorkflows>();
builder.Services.AddScoped<ReviewerDocumentWorkflows>();
builder.Services.AddScoped<IReviewerDocumentMetadata>(services => services.GetRequiredService<ReviewerDocumentWorkflows>());
builder.Services.AddScoped<IReviewReassignment, ReviewReassignment>();
builder.Services.AddScoped<WorkflowCommands>();
builder.Services.AddScoped<DocumentWorkflows>();
builder.Services.AddScoped<KycScanJobs>();
builder.Services.AddSingleton<DemoKycSamples>();
builder.Services.AddSingleton<IFileStore, S3FileStore>();
builder.Services.AddSingleton<IMalwareScanner, ClamAvScanner>();
if (builder.Configuration["ClamAv:Host"] is not null)
{
    builder.Services.AddHostedService<KycScanWorker>();
}
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing.AddSource(RequestTelemetry.SourceName))
    .WithMetrics(metrics => metrics.AddMeter(RequestTelemetry.SourceName));

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 64 * 1024;
});
var app = builder.Build();

if (app.Configuration.GetValue<bool>("Portal:EvaluatorAccessEnabled"))
{
    app.UseMiddleware<EvaluatorAccess>(trustedProxy
        ?? throw new InvalidOperationException("Evaluator access requires a trusted portal proxy."));
}

if (proxyAddress is not null)
    app.UseForwardedHeaders();

if (migrate || seedAdmin || evaluate)
{
    var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Banking.Api.Migrations");
    try
    {
        await using var scope = app.Services.CreateAsyncScope();
        if (evaluate)
        {
            return await scope.ServiceProvider.GetRequiredService<AssistantEvaluation>().Run(Console.Out, CancellationToken.None);
        }
        if (migrate)
        {
            await scope.ServiceProvider.GetRequiredService<PortalDbContext>().Database.MigrateAsync();
            logger.LogInformation("Database migrations applied");
        }
        else
        {
            await scope.ServiceProvider.GetRequiredService<IdentityWorkflows>().SeedAdmin(
                app.Configuration["Admin:Email"] ?? "", app.Configuration["Admin:Password"] ?? "",
                app.Configuration["Admin:FullName"] ?? "Demo Administrator");
            logger.LogInformation("Bootstrap administrator is ready for MFA enrollment");
        }
        return 0;
    }
    catch (Exception exception)
    {
        logger.LogError("Portal maintenance command failed with {ErrorType}", exception.GetType().Name);
        return 1;
    }
    finally
    {
        await app.DisposeAsync();
    }
}

app.UseMiddleware<RequestTelemetry>();
var requestFailures = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Banking.Api.RequestFailures");
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    SuppressDiagnosticsCallback = _ => true,
    StatusCodeSelector = exception =>
    {
        if (exception is BadHttpRequestException request)
        {
            return request.StatusCode;
        }
        requestFailures.LogError("Request failed with {ErrorType}", exception.GetType().Name);
        return StatusCodes.Status500InternalServerError;
    },
});
app.UseStatusCodePages();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseStaticFiles();
app.UseRouting();
app.UsePortalIdentity();
app.MapPortalIdentity();
app.MapCustomerProfiles();
app.MapProductCatalogue();
app.MapKyc(app.MapApplications());
app.MapReviewer();
app.MapCustomerNotifications();
app.MapTickets();
app.MapAssistant();

app.MapGet("/api/v1/health", HealthEndpoints.GetReadinessAsync)
    .WithName("Readiness")
    .Produces<HealthStatusResponse>()
    .Produces<HealthStatusResponse>(StatusCodes.Status503ServiceUnavailable);
app.MapGet("/api/v1/health/live", HealthEndpoints.GetLiveness)
    .WithName("Liveness")
    .Produces<HealthStatusResponse>();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().WithName("OpenApi");
}

app.MapFallback("/api/{**path}", () => Results.NotFound()).WithName("UnknownApiRoute");
app.MapFallbackToFile("index.html").WithName("Portal");

app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Banking.Api.Startup")
    .LogInformation("Portal host configured");
await app.RunAsync();
return 0;

public partial class Program;
