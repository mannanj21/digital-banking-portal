using System.Text.Json;
using Amazon.S3;
using Banking.Api.Foundation;
using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Audit;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Notifications;
using Banking.Api.Modules.Products;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static Banking.Api.Foundation.WorkflowCommands;

namespace Banking.Api.Modules.Documents;

internal sealed class DocumentWorkflows(PortalDbContext db, IDocumentApplications applications, IProductDefinitions products,
    DemoKycSamples samples, IFileStore files, WorkflowCommands commands, IAuditTrail audit, TimeProvider clock)
{
    public async Task<IResult> List(HttpContext http, Guid id)
    {
        http.Response.Headers.CacheControl = "no-store";
        var actor = SessionIdentity.From(http.User)!;
        if (await applications.FindOwned(id, actor.UserId, http.RequestAborted) is null)
        {
            return Results.NotFound();
        }
        var docs = await db.Documents.AsNoTracking().Where(doc => doc.ApplicationId == id)
            .OrderBy(doc => doc.DocumentType).ThenByDescending(doc => doc.AttemptNo).ToArrayAsync(http.RequestAborted);
        return Results.Ok(docs.Select(View).ToArray());
    }

    public async Task<IResult> Initiate(HttpContext http, Guid id, InitiateUpload input)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        var app = await applications.FindOwned(id, actor.UserId, cancellation);
        if (app is null)
        {
            return Results.NotFound();
        }
        if (input.CommandId == Guid.Empty)
        {
            return Error(400, "COMMAND_ID_REQUIRED");
        }
        var fingerprint = Fingerprint("INITIATE_UPLOAD", new { id, input });
        if (await commands.Find(actor.UserId, input.CommandId, cancellation) is { } receipt)
        {
            if (receipt.Fingerprint != fingerprint)
            {
                return Error(409, "COMMAND_REUSED");
            }
            var past = await Find(id, receipt.ResultId, cancellation);
            return past is not null && past.IsCurrent && past.Status == KycStatus.Uploading &&
                past.UploadExpiresAt > clock.GetUtcNow() && await applications.CanEdit(app, past.DocumentType, cancellation)
                ? await Upload(past, cancellation) : Error(409, "UPLOAD_EXPIRED");
        }
        if (!await applications.CanEdit(app, input.DocumentType, cancellation))
        {
            return Error(409, "APPLICATION_STATE_INVALID");
        }
        if (input.SizeBytes is < 1 or > KycDocument.MaxBytes || input.ContentType is not ("application/pdf" or "image/jpeg" or "image/png"))
        {
            return Error(400, "KYC_FILE_RESTRICTION");
        }
        var product = await products.Find(app.ProductId, cancellation);
        if (product is null || !product.RequiredDocuments.Any(document => document.DocumentType == input.DocumentType))
        {
            return Error(400, "DOCUMENT_TYPE_INVALID");
        }
        var sample = input.SampleId is { Length: <= 40 } ? samples.Find(input.SampleId) : null;
        if (sample is null || sample.SizeBytes != input.SizeBytes || sample.ContentType != input.ContentType ||
            !sample.DocumentTypes.Contains(input.DocumentType, StringComparer.Ordinal))
        {
            return Error(400, "DEMO_SAMPLE_REQUIRED");
        }
        var previous = await db.Documents.Where(doc => doc.ApplicationId == id && doc.DocumentType == input.DocumentType)
            .OrderByDescending(doc => doc.AttemptNo).FirstOrDefaultAsync(cancellation);
        var attempt = (previous?.AttemptNo ?? 0) + 1;
        if (attempt > 3)
        {
            return Error(409, "DOCUMENT_ATTEMPTS_EXHAUSTED");
        }
        if (previous is { IsCurrent: true, Status: KycStatus.Scanning })
        {
            return Error(409, "DOCUMENT_SCAN_PENDING");
        }
        var now = clock.GetUtcNow();
        var docId = Guid.NewGuid();
        var doc = new KycDocument
        {
            Id = docId,
            ApplicationId = app.Id,
            DocumentType = input.DocumentType,
            OriginalFilename = sample.FileName,
            ContentType = input.ContentType,
            SizeBytes = input.SizeBytes,
            StorageKey = $"uploads/{docId:N}",
            ExpectedSha256 = sample.Sha256,
            AttemptNo = attempt,
            CreatedAt = now,
            UpdatedAt = now,
            UploadExpiresAt = now.AddMinutes(5),
        };
        // Signing succeeds before altering the current attempt. The filter commits both document rows together.
        var policy = await files.Presign(doc.QuarantineKey, doc.ContentType, doc.SizeBytes, doc.UploadExpiresAt, cancellation);
        if (previous is { IsCurrent: true })
        {
            Supersede(previous);
            await db.SaveChangesAsync(cancellation);
        }
        db.Documents.Add(doc);
        commands.Record(actor.UserId, input.CommandId, fingerprint, doc.Id);
        await applications.TouchDraft(id, cancellation);
        await Record(http, actor, doc.Id, "DOCUMENT_UPLOAD_STARTED");
        return Results.Created($"/api/v1/applications/{id}/documents/{doc.Id}", new DocumentUpload(View(doc), policy));
    }

    public async Task<IResult> Complete(HttpContext http, Guid id, Guid docId, CompleteUpload input)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        var app = await applications.FindOwned(id, actor.UserId, cancellation);
        var doc = app is null ? null : await Find(id, docId, cancellation);
        if (doc is null || app is null)
        {
            return Results.NotFound();
        }
        if (input.CommandId == Guid.Empty)
        {
            return Error(400, "COMMAND_ID_REQUIRED");
        }
        var fingerprint = Fingerprint("COMPLETE_UPLOAD", new { id, docId });
        if (await commands.Find(actor.UserId, input.CommandId, cancellation) is { } receipt)
        {
            return receipt.Fingerprint == fingerprint ? Accepted(doc) : Error(409, "COMMAND_REUSED");
        }
        if (!doc.IsCurrent || !await applications.CanEdit(app, doc.DocumentType, cancellation))
        {
            return Error(409, "APPLICATION_STATE_INVALID");
        }
        if (doc.StorageVersion is not null)
        {
            commands.Record(actor.UserId, input.CommandId, fingerprint, doc.Id);
            return Accepted(doc);
        }
        var now = clock.GetUtcNow();
        if (doc.Status != KycStatus.Uploading || doc.UploadExpiresAt <= now)
        {
            return Error(409, "UPLOAD_EXPIRED");
        }
        StoredUpload? stored;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            stored = await files.Inspect(doc.QuarantineKey, deadline.Token);
        }
        catch (Exception exception) when (!cancellation.IsCancellationRequested && exception is AmazonS3Exception or OperationCanceledException or HttpRequestException)
        {
            return Error(503, "KYC_STORAGE_UNAVAILABLE");
        }
        if (stored is null)
        {
            return Error(409, "UPLOAD_NOT_FOUND");
        }
        if (string.IsNullOrEmpty(stored.Version) || stored.Version == "null" || stored.Size != doc.SizeBytes || stored.ContentType != doc.ContentType)
        {
            return Error(409, "UPLOAD_METADATA_MISMATCH");
        }
        doc.StorageVersion = stored.Version;
        doc.Status = KycStatus.Scanning;
        doc.UpdatedAt = now;
        db.OutboxEvents.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventType = "KYC_SCAN",
            Payload = JsonSerializer.Serialize(doc.Id),
            IdempotencyKey = $"kyc-scan:{doc.Id:N}",
            CreatedAt = now,
            NextAttemptAt = now,
        });
        commands.Record(actor.UserId, input.CommandId, fingerprint, doc.Id);
        await applications.TouchDraft(id, cancellation);
        await Record(http, actor, doc.Id, "DOCUMENT_SCAN_QUEUED");
        return Accepted(doc);
    }

    public async Task<IResult> Remove(HttpContext http, Guid id, Guid docId, Guid commandId)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        var app = await applications.FindOwned(id, actor.UserId, cancellation);
        var doc = app is null ? null : await Find(id, docId, cancellation);
        if (doc is null || app is null)
        {
            return Results.NotFound();
        }
        if (commandId == Guid.Empty)
        {
            return Error(400, "COMMAND_ID_REQUIRED");
        }
        var fingerprint = Fingerprint("REMOVE_DOCUMENT", new { id, docId });
        if (await commands.Find(actor.UserId, commandId, cancellation) is { } receipt)
        {
            return receipt.Fingerprint == fingerprint ? Results.NoContent() : Error(409, "COMMAND_REUSED");
        }
        if (!doc.IsCurrent || !await applications.CanEdit(app, doc.DocumentType, cancellation))
        {
            return Error(409, "APPLICATION_STATE_INVALID");
        }
        if (doc.Status == KycStatus.Scanning)
        {
            return Error(409, "DOCUMENT_SCAN_PENDING");
        }
        Supersede(doc);
        commands.Record(actor.UserId, commandId, fingerprint, doc.Id);
        await applications.TouchDraft(id, cancellation);
        await Record(http, actor, doc.Id, "DOCUMENT_REMOVED");
        return Results.NoContent();
    }

    private Task<KycDocument?> Find(Guid appId, Guid docId, CancellationToken cancellation) =>
        db.Documents.SingleOrDefaultAsync(doc => doc.Id == docId && doc.ApplicationId == appId, cancellation);

    private async Task<IResult> Upload(KycDocument doc, CancellationToken cancellation) =>
        Results.Created($"/api/v1/applications/{doc.ApplicationId}/documents/{doc.Id}", new DocumentUpload(View(doc),
            await files.Presign(doc.QuarantineKey, doc.ContentType, doc.SizeBytes, doc.UploadExpiresAt, cancellation)));

    private static IResult Accepted(KycDocument doc) => Results.Json(View(doc), statusCode: StatusCodes.Status202Accepted);

    internal static DocumentView View(KycDocument doc) => new(doc.Id, doc.DocumentType, doc.Status, doc.OriginalFilename,
        doc.ContentType, doc.SizeBytes, doc.ScanReasonCode, doc.AttemptNo, doc.IsCurrent, doc.CreatedAt, doc.UpdatedAt, doc.RejectionReason);

    private void Supersede(KycDocument doc)
    {
        doc.IsCurrent = false;
        doc.Status = KycStatus.Superseded;
        doc.UpdatedAt = clock.GetUtcNow();
    }

    private Task Record(HttpContext http, SessionIdentity actor, Guid docId, string action) => audit.AppendAsync(action, "DOCUMENT", docId,
        actor.UserId, actor.Role, http.TraceIdentifier, http.Connection.RemoteIpAddress?.ToString());
}
