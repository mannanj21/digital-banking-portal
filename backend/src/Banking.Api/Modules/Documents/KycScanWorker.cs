using System.Security.Cryptography;
using System.Text.Json;
using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Audit;
using Banking.Api.Modules.Notifications;
using Banking.Api.Modules.Profiles;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Documents;

internal sealed class KycScanWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<KycScanWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextCleanup = clock.GetUtcNow();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                if (clock.GetUtcNow() >= nextCleanup)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<KycScanJobs>().ExpireUploads(stoppingToken);
                    nextCleanup = clock.GetUtcNow().AddHours(1);
                }
                for (var index = 0; index < 4; index++)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (!await scope.ServiceProvider.GetRequiredService<KycScanJobs>().RunNext(stoppingToken))
                    {
                        break;
                    }
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("KYC background work failed with {ErrorType}", exception.GetType().Name);
            }
        }
    }
}

internal sealed class KycScanJobs(PortalDbContext db, IFileStore files, IMalwareScanner scanner,
    IDocumentApplications applications, IApplicationProfiles profiles, IApplicationNotifications notifications,
    IAuditTrail audit, TimeProvider clock, ILogger<KycScanJobs> logger)
{
    public async Task<bool> RunNext(CancellationToken cancellation)
    {
        var message = await OutboxLeases.Claim(db, "KYC_SCAN", clock.GetUtcNow(), cancellation);
        if (message is null)
        {
            return false;
        }
        var documentId = JsonSerializer.Deserialize<Guid>(message.Payload);
        var document = await db.Documents.AsNoTracking().SingleOrDefaultAsync(doc => doc.Id == documentId, cancellation);
        if (document is not { Status: KycStatus.Scanning, StorageVersion: not null, IsCurrent: true })
        {
            await Finish(message, documentId, null, null, null, cancellation);
            return true;
        }

        string? reason = null;
        string? sha = null;
        string? error = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var bytes = await files.ReadVersion(document.QuarantineKey, document.StorageVersion, document.SizeBytes, deadline.Token);
            sha = Convert.ToHexString(SHA256.HashData(bytes));
            if (sha != document.ExpectedSha256)
            {
                reason = "UNREADABLE";
            }
            else if (await scanner.HasMalware(bytes, deadline.Token))
            {
                reason = "MALWARE";
            }
            else
            {
                reason = KycInspection.Check(document.ContentType, bytes);
                if (reason is null)
                {
                    await files.Promote(PrivateKey(documentId), document.ContentType, bytes, deadline.Token);
                }
            }
        }
        catch (Exception exception) when (!cancellation.IsCancellationRequested)
        {
            error = exception.GetType().Name;
            logger.LogWarning("Document inspection could not finish with {ErrorType}", error);
        }

        var finished = await Finish(message, documentId, sha, reason, error, cancellation);
        if (finished)
        {
            try
            {
                using var cleanup = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                cleanup.CancelAfter(TimeSpan.FromSeconds(5));
                await files.RemoveQuarantineVersion(document.QuarantineKey, document.StorageVersion, cleanup.Token);
            }
            catch (Exception exception) when (!cancellation.IsCancellationRequested)
            {
                logger.LogWarning("Quarantine lifecycle will recover cleanup after {ErrorType}", exception.GetType().Name);
            }
        }
        return true;
    }

    private async Task<bool> Finish(OutboxMessage claimed, Guid documentId, string? sha, string? reason, string? error, CancellationToken cancellation)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(91824001)", cancellation);
        var message = await db.OutboxEvents.SingleOrDefaultAsync(row => row.Id == claimed.Id && row.LeaseId == claimed.LeaseId &&
            row.Status == "PENDING", cancellation);
        if (message is null)
        {
            return false;
        }
        var now = clock.GetUtcNow();
        message.Attempts++;
        message.LeaseId = null;
        message.LastError = error;
        if (error is not null && message.Attempts < 3)
        {
            message.NextAttemptAt = now.AddSeconds(5 * message.Attempts);
            await db.SaveChangesAsync(cancellation);
            await transaction.CommitAsync(cancellation);
            return false;
        }
        var document = await db.Documents.FindAsync([documentId], cancellation);
        if (document is { Status: KycStatus.Scanning, StorageVersion: not null, IsCurrent: true })
        {
            if (error is not null || reason is not null)
            {
                await Block(document, reason ?? "UNREADABLE", now, cancellation);
            }
            else if (sha is not null)
            {
                document.Status = KycStatus.Clean;
                document.Sha256 = sha;
                document.StorageKey = PrivateKey(document.Id);
                document.UpdatedAt = now;
                await Audit(document.Id, "DOCUMENT_CLEAN");
            }
        }
        message.Status = error is null ? "PROCESSED" : "DEAD";
        message.ProcessedAt = now;
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return true;
    }

    public async Task ExpireUploads(CancellationToken cancellation)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(91824001)", cancellation);
        var now = clock.GetUtcNow();
        var expired = await db.Documents.Where(row => row.IsCurrent && row.Status == KycStatus.Uploading && row.UploadExpiresAt <= now)
            .OrderBy(row => row.UploadExpiresAt).ThenBy(row => row.Id).Take(50).ToArrayAsync(cancellation);
        foreach (var document in expired)
        {
            await Block(document, "UNREADABLE", now, cancellation);
        }
        await transaction.CommitAsync(cancellation);
    }

    private async Task Block(KycDocument document, string reason, DateTimeOffset now, CancellationToken cancellation)
    {
        document.Status = KycStatus.Blocked;
        document.ScanReasonCode = reason;
        document.UpdatedAt = now;
        var app = await applications.FindForScan(document.ApplicationId, cancellation);
        if (app is not null)
        {
            var customer = await profiles.Get(app.CustomerId, cancellation);
            notifications.Queue(app.CustomerId, app.Id, app.ReferenceNo, "DOCUMENT_BLOCKED", "A document needs attention",
                "The document could not be accepted. Open your application for the next step.", $"kyc-blocked:{document.Id:N}",
                customer is { EmailUpdatesEnabled: true } ? customer.Email : null);
        }
        await Audit(document.Id, "DOCUMENT_BLOCKED");
    }

    private Task Audit(Guid document, string action) => audit.AppendAsync(action, "DOCUMENT", document, null, "System", Guid.NewGuid().ToString("N"), null);
    private static string PrivateKey(Guid document) => $"documents/{document:N}";
}
