using System.Security.Cryptography;
using System.Text.Json;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Audit;

internal sealed class AuditEntry
{
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public Guid? ActorId { get; set; }
    public required string ActorRole { get; set; }
    public required string Action { get; set; }
    public required string EntityType { get; set; }
    public Guid? EntityId { get; set; }
    public string? IpAddress { get; set; }
    public required string CorrelationId { get; set; }
    public string Metadata { get; set; } = "{}";
    public required string PrevHash { get; set; }
    public required string RowHash { get; set; }

    public string ComputeHash() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        Sequence,
        Id,
        Time = OccurredAt.ToUnixTimeMilliseconds(),
        ActorId,
        ActorRole,
        Action,
        EntityType,
        EntityId,
        IpAddress,
        CorrelationId,
        Metadata = JsonSerializer.Deserialize<JsonElement>(Metadata),
        PrevHash,
    })));
}

internal interface IAuditTrail
{
    Task AppendAsync(string action, string entityType, Guid? entityId, Guid? actorId, string actorRole,
        string correlationId, string? ipAddress);
}

internal sealed class AuditTrail(PortalDbContext db, TimeProvider clock) : IAuditTrail
{
    internal const string Genesis = "0000000000000000000000000000000000000000000000000000000000000000";

    public async Task AppendAsync(string action, string entityType, Guid? entityId, Guid? actorId, string actorRole,
        string correlationId, string? ipAddress)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Audit append requires a transaction.");
        }

        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(91824001)");
        var previous = await db.AuditLogs.AsNoTracking().OrderByDescending(row => row.Sequence).FirstOrDefaultAsync();
        var row = new AuditEntry
        {
            Sequence = (previous?.Sequence ?? 0) + 1,
            Id = Guid.NewGuid(),
            OccurredAt = DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds()),
            ActorId = actorId,
            ActorRole = actorRole,
            Action = action,
            EntityId = entityId,
            EntityType = entityType,
            CorrelationId = correlationId,
            IpAddress = ipAddress,
            PrevHash = previous?.RowHash ?? Genesis,
            RowHash = "",
        };
        row.RowHash = row.ComputeHash();
        db.AuditLogs.Add(row);
        await db.SaveChangesAsync();
    }

    public static void Configure(ModelBuilder model)
    {
        model.Entity<AuditEntry>(entity =>
        {
            entity.ToTable("audit_logs").HasKey(row => row.Sequence);
            entity.Property(row => row.Sequence).ValueGeneratedNever();
            entity.HasIndex(row => row.Id).IsUnique();
            entity.Property(row => row.ActorRole).HasMaxLength(20);
            entity.Property(row => row.Action).HasMaxLength(40);
            entity.Property(row => row.EntityType).HasMaxLength(30);
            entity.Property(row => row.CorrelationId).HasMaxLength(32);
            entity.Property(row => row.IpAddress).HasMaxLength(45);
            entity.Property(row => row.Metadata).HasColumnType("jsonb");
            entity.Property(row => row.PrevHash).HasMaxLength(64);
            entity.Property(row => row.RowHash).HasMaxLength(64);
        });
    }
}

internal sealed class AuditVerifier(IServiceScopeFactory scopes, ILogger<AuditVerifier> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
                var previous = AuditTrail.Genesis;
                long sequence = 0;
                var valid = true;
                await foreach (var entry in db.AuditLogs.AsNoTracking().OrderBy(row => row.Sequence)
                    .AsAsyncEnumerable().WithCancellation(stoppingToken))
                {
                    if (entry.Sequence != ++sequence || entry.PrevHash != previous || entry.ComputeHash() != entry.RowHash)
                    {
                        valid = false;
                        break;
                    }
                    previous = entry.RowHash;
                }
                if (valid)
                {
                    logger.LogInformation("Audit chain verified");
                }
                else
                {
                    logger.LogCritical("Audit chain verification failed");
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Audit verification unavailable with {ErrorType}", exception.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
