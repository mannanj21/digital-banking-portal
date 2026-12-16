using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Notifications;

internal static class OutboxLeases
{
    public static async Task<OutboxMessage?> Claim(PortalDbContext db, string eventType, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(91824002)", cancellationToken);
        var message = await db.OutboxEvents.Where(row => row.EventType == eventType && row.Status == "PENDING" && row.NextAttemptAt <= now)
            .OrderBy(row => row.NextAttemptAt).ThenBy(row => row.Id).FirstOrDefaultAsync(cancellationToken);
        if (message is not null)
        {
            message.LeaseId = Guid.NewGuid();
            message.NextAttemptAt = now.AddMinutes(2);
            await db.SaveChangesAsync(cancellationToken);
            db.Entry(message).State = EntityState.Detached;
        }
        await transaction.CommitAsync(cancellationToken);
        return message;
    }
}
