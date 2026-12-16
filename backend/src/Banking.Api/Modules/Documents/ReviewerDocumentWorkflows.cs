using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Audit;
using Banking.Api.Modules.Identity;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static Banking.Api.Foundation.WorkflowCommands;

namespace Banking.Api.Modules.Documents;

internal sealed record ReviewDocumentAccess(Guid ApplicationId, string Status, long RowVersion);
internal sealed record ReviewDocumentCommand(Guid CommandId, long RowVersion, string? ReasonCode);
internal sealed record ReviewDocumentResult(DocumentView Document, long RowVersion);
internal sealed record DocumentViewGrant(string Url, DateTimeOffset ExpiresAt);

internal interface IReviewDocumentApplications
{
    Task<ReviewDocumentAccess?> FindAssigned(Guid id, Guid reviewerId, CancellationToken cancellationToken);
    Task<long> TouchReviewedDocument(Guid id, CancellationToken cancellationToken);
}

internal interface IReviewerDocumentMetadata
{
    Task<DocumentView[]> List(Guid applicationId, CancellationToken cancellationToken);
}

internal sealed class ReviewerDocumentWorkflows(PortalDbContext db, IReviewDocumentApplications applications, IFileStore files,
    Banking.Api.Foundation.WorkflowCommands commands, IAuditTrail audit, TimeProvider clock) : IReviewerDocumentMetadata
{
    public static readonly string[] Rejections = ["UNREADABLE", "INCOMPLETE", "EXPIRED_DOCUMENT", "DETAILS_MISMATCH", "WRONG_DOCUMENT", "INVALID_DOCUMENT"];

    public async Task<DocumentView[]> List(Guid applicationId, CancellationToken cancellationToken)
    {
        var rows = await db.Documents.AsNoTracking().Where(row => row.ApplicationId == applicationId)
            .OrderBy(row => row.DocumentType).ThenByDescending(row => row.AttemptNo).ToArrayAsync(cancellationToken);
        return rows.Select(DocumentWorkflows.View).ToArray();
    }

    public async Task<IResult> Decide(HttpContext http, Guid id, ReviewDocumentCommand input, bool verify)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        var (access, document) = await Scoped(id, actor.UserId, cancellation);
        if (access is null || document is null)
        {
            return Results.NotFound();
        }
        if (input.CommandId == Guid.Empty)
        {
            return Error(400, "COMMAND_ID_REQUIRED");
        }
        var action = verify ? "DOCUMENT_VERIFIED" : "DOCUMENT_REJECTED";
        var fingerprint = Fingerprint(action, new { id, input });
        if (await commands.Find(actor.UserId, input.CommandId, cancellation) is { } receipt)
        {
            return receipt.Fingerprint == fingerprint ? Results.Ok(new ReviewDocumentResult(DocumentWorkflows.View(document), access.RowVersion))
                : Error(409, "COMMAND_REUSED");
        }
        if (access.RowVersion != input.RowVersion)
        {
            return Error(409, "APPLICATION_CHANGED");
        }
        if (access.Status != ApplicationStatus.UnderReview || !document.IsCurrent || document.Status != KycStatus.Clean)
        {
            return Error(409, "DOCUMENT_VERDICT_UNAVAILABLE");
        }
        if (verify ? input.ReasonCode is not null : !Rejections.Contains(input.ReasonCode, StringComparer.Ordinal))
        {
            return Error(400, "DOCUMENT_REJECTION_INVALID");
        }
        document.Status = verify ? KycStatus.Verified : KycStatus.Rejected;
        document.VerifiedBy = verify ? actor.UserId : null;
        document.RejectionReason = input.ReasonCode;
        document.UpdatedAt = clock.GetUtcNow();
        var version = await applications.TouchReviewedDocument(access.ApplicationId, cancellation);
        commands.Record(actor.UserId, input.CommandId, fingerprint, document.Id);
        await Record(http, actor, document.Id, action);
        return Results.Ok(new ReviewDocumentResult(DocumentWorkflows.View(document), version));
    }

    public async Task<IResult> ViewUrl(HttpContext http, Guid id)
    {
        var actor = SessionIdentity.From(http.User)!;
        var (_, document) = await Scoped(id, actor.UserId, http.RequestAborted);
        if (document is not { Sha256: not null } || !document.StorageKey.StartsWith("documents/", StringComparison.Ordinal))
        {
            return Results.NotFound();
        }
        await Record(http, actor, id, "DOCUMENT_VIEW_GRANTED");
        var expires = clock.GetUtcNow().AddSeconds(60);
        var url = await files.PresignView(document.StorageKey, document.ContentType, expires, http.RequestAborted);
        return Results.Ok(new DocumentViewGrant(url, expires));
    }

    private async Task<(ReviewDocumentAccess?, KycDocument?)> Scoped(Guid id, Guid reviewer, CancellationToken cancellation)
    {
        var applicationId = await db.Documents.Where(row => row.Id == id).Select(row => (Guid?)row.ApplicationId).SingleOrDefaultAsync(cancellation);
        if (applicationId is not { } application || await applications.FindAssigned(application, reviewer, cancellation) is not { } access)
        {
            return (null, null);
        }
        return (access, await db.Documents.SingleOrDefaultAsync(row => row.Id == id && row.ApplicationId == application, cancellation));
    }

    private Task Record(HttpContext http, SessionIdentity actor, Guid id, string action) => audit.AppendAsync(action, "DOCUMENT", id,
        actor.UserId, actor.Role, http.TraceIdentifier, http.Connection.RemoteIpAddress?.ToString());
}
