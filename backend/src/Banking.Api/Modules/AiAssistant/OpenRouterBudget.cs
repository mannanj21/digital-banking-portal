using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.AiAssistant;

internal sealed class OpenRouterAttempt
{
    public Guid Id { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? BlockedUntil { get; set; }
}

internal interface IOpenRouterBudget
{
    Task<Guid> Reserve(CancellationToken cancellation);
    Task Throttle(Guid attempt, TimeSpan retryAfter, CancellationToken cancellation);
}

internal sealed class OpenRouterBudget(PortalDbContext db, IConfiguration config, TimeProvider clock) : IOpenRouterBudget
{
    private const int RequestsPerMinute = 20;

    public async Task<Guid> Reserve(CancellationToken cancellation)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(91824009)", cancellation);
        var now = clock.GetUtcNow();
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var attempts = db.OpenRouterAttempts.Where(row => row.CreatedAt >= day);
        var cap = Math.Clamp(config.GetValue("OpenRouter:DailyRequests", 50), 1, 50);
        if (await db.OpenRouterAttempts.AnyAsync(row => row.CreatedAt > now.AddHours(-24) && row.BlockedUntil > now, cancellation) ||
            await attempts.CountAsync(cancellation) >= cap ||
            await db.OpenRouterAttempts.CountAsync(row => row.CreatedAt > now.AddMinutes(-1), cancellation) >= RequestsPerMinute)
        {
            throw new LlmUnavailable("OPENROUTER_QUOTA");
        }
        var attempt = new OpenRouterAttempt { Id = Guid.NewGuid(), CreatedAt = now };
        db.OpenRouterAttempts.Add(attempt);
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return attempt.Id;
    }

    public Task Throttle(Guid attempt, TimeSpan retryAfter, CancellationToken cancellation)
    {
        var until = clock.GetUtcNow().AddSeconds(Math.Clamp(retryAfter.TotalSeconds, 30, 86_400));
        return db.OpenRouterAttempts.Where(row => row.Id == attempt)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.BlockedUntil, (DateTimeOffset?)until), cancellation);
    }
}
