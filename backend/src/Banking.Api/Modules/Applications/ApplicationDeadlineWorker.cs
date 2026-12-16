using Banking.Api.Modules.Notifications;
using Banking.Api.Modules.Profiles;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Applications;

internal sealed class ApplicationDeadlineWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<ApplicationDeadlineWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        do
        {
            try
            {
                await Run(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Application deadline run failed with {ErrorType}", exception.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task Run(CancellationToken cancellation)
    {
        var now = clock.GetUtcNow();
        await using var discovery = scopes.CreateAsyncScope();
        var candidates = await discovery.ServiceProvider.GetRequiredService<PortalDbContext>().Applications
            .Where(app => (app.Status == ApplicationStatus.Draft && app.ExpiresAt <= now.AddDays(5)) ||
                          (app.Status == ApplicationStatus.InfoRequested && app.ExpiresAt <= now.AddDays(23)))
            .OrderBy(app => app.ExpiresAt).Select(app => app.Id).ToArrayAsync(cancellation);
        foreach (var id in candidates)
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var db = services.GetRequiredService<PortalDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(91824001)", cancellation);
            var app = await db.Applications.SingleOrDefaultAsync(row => row.Id == id, cancellation);
            if (app?.ExpiresAt is not { } deadline)
            {
                continue;
            }

            var due = Due(app.Status, deadline, now);
            if (due == DeadlineEvent.None)
            {
                continue;
            }
            if (due == DeadlineEvent.Expire)
            {
                var previous = app.Status;
                app.Status = ApplicationStatus.Expired;
                app.ExpiresAt = null;
                app.AssignedReviewerId = null;
                app.UpdatedAt = now;
                app.RowVersion++;
                var reason = previous == ApplicationStatus.Draft ? "DRAFT_EXPIRED" : "INFO_REQUEST_EXPIRED";
                await services.GetRequiredService<ApplicationRecords>().Transition(app, previous, reason,
                    "Application expired", "The time to complete your application has ended.", null, "System", Guid.NewGuid().ToString("N"));
            }
            else
            {
                var notifications = services.GetRequiredService<IApplicationNotifications>();
                var key = $"deadline:{app.Id:N}:{deadline.UtcTicks}:{due}";
                if (await notifications.Exists(app.CustomerId, key, cancellation))
                {
                    continue;
                }
                var profile = await services.GetRequiredService<IApplicationProfiles>().Get(app.CustomerId, cancellation);
                var draft = due == DeadlineEvent.DraftReminder;
                var type = draft ? "DRAFT_EXPIRING" : due == DeadlineEvent.InfoDay14 ? "INFO_REMINDER_DAY_14" : "INFO_REMINDER_DAY_7";
                notifications.Queue(app.CustomerId, app.Id, app.ReferenceNo, type,
                    draft ? "Draft expiring soon" : "Application information reminder",
                    draft ? "Complete and submit your draft before it expires." : "Open your application to respond to the requested corrections.",
                    key, profile is { EmailUpdatesEnabled: true } ? profile.Email : null);
            }
            await db.SaveChangesAsync(cancellation);
            await transaction.CommitAsync(cancellation);
        }
    }

    internal static DeadlineEvent Due(string status, DateTimeOffset deadline, DateTimeOffset now) => status switch
    {
        ApplicationStatus.Draft when now >= deadline => DeadlineEvent.Expire,
        ApplicationStatus.InfoRequested when now >= deadline => DeadlineEvent.Expire,
        ApplicationStatus.Draft when now >= deadline.AddDays(-5) => DeadlineEvent.DraftReminder,
        ApplicationStatus.InfoRequested when now >= deadline.AddDays(-16) => DeadlineEvent.InfoDay14,
        ApplicationStatus.InfoRequested when now >= deadline.AddDays(-23) => DeadlineEvent.InfoDay7,
        _ => DeadlineEvent.None,
    };
}

internal enum DeadlineEvent { None, DraftReminder, InfoDay7, InfoDay14, Expire }
