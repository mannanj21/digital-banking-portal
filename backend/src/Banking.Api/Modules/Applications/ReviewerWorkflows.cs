using System.Globalization;
using System.Text.Json;
using Banking.Api.Foundation;
using Banking.Api.Modules.Audit;
using Banking.Api.Modules.Documents;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Products;
using Banking.Api.Modules.Profiles;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static Banking.Api.Foundation.WorkflowCommands;

namespace Banking.Api.Modules.Applications;

internal sealed record ReviewCommand(Guid CommandId, long RowVersion);
internal sealed record RequestApplicationInformation(Guid CommandId, long RowVersion, string Message, string[] RequestedFields, string[] RequestedDocumentTypes);
internal sealed record ReviewDecision(Guid CommandId, long RowVersion, string Decision, string? ReasonCode, string? Note);
internal sealed record ReviewQueueItem(Guid Id, Guid ProductId, string ProductName, string ReferenceNo, string Status,
    long RowVersion, DateTimeOffset? SubmittedAt, DateTimeOffset UpdatedAt, bool CanClaim);
internal sealed record ReviewedProfile(string FullName, string Email, DateOnly? DateOfBirth, string? Mobile, string? AddressLine1,
    string? AddressLine2, string? City, string? State, string? PinCode, string? MaskedPan, string? AadhaarLast4, string? EmploymentType,
    string? AnnualIncomeInr);
internal sealed record ReviewApplicationDetail(Guid Id, Guid ProductId, string ProductName, string ReferenceNo, string Status, long RowVersion,
    DateTimeOffset? SubmittedAt, DateTimeOffset? DecidedAt, bool IncomeReviewRequired, JsonElement FormData, ReviewedProfile Profile,
    int SnapshotRevision, DocumentView[] Documents, ApplicationHistory[] History, OpenInformation? InformationRequest,
    PublicRejection? Rejection, string? DecisionNote);
internal sealed record ReviewMutation(Guid Id, string Status, long RowVersion);
internal sealed record RevealedPan(string Pan);

internal sealed class ReviewerWorkflows(PortalDbContext db, IProductDefinitions products, IApplicationDocuments documents,
    IReviewerDocumentMetadata documentMetadata, IApplicationProfiles profiles, ApplicationRecords records, WorkflowCommands commands,
    AuthSessions sessions, PanProtection pan, IAuditTrail audit, TimeProvider clock)
{
    public async Task<IResult> Queue(HttpContext http, string? status, int? page, int? pageSize)
    {
        http.Response.Headers.CacheControl = "no-store";
        var reviewer = SessionIdentity.From(http.User)!.UserId;
        var query = db.Applications.AsNoTracking().Where(row =>
            (row.AssignedReviewerId == null && (row.Status == ApplicationStatus.Submitted || row.Status == ApplicationStatus.InfoRequested)) ||
            (row.AssignedReviewerId == reviewer && (row.Status == ApplicationStatus.UnderReview || row.Status == ApplicationStatus.InfoRequested ||
                row.Status == ApplicationStatus.Approved || row.Status == ApplicationStatus.Rejected)));
        if (status is not null)
        {
            if (status is not (ApplicationStatus.Submitted or ApplicationStatus.UnderReview or ApplicationStatus.InfoRequested or
                ApplicationStatus.Approved or ApplicationStatus.Rejected))
            {
                return Error(400, "REVIEW_STATUS_INVALID");
            }
            query = query.Where(row => row.Status == status);
        }
        else
        {
            query = query.Where(row => row.Status != ApplicationStatus.Approved && row.Status != ApplicationStatus.Rejected);
        }

        var size = Math.Clamp(pageSize ?? 25, 1, 100);
        var offset = (Math.Clamp(page ?? 1, 1, 1000) - 1) * size;
        var rows = await query.OrderBy(row => row.SubmittedAt).ThenBy(row => row.Id).Skip(offset).Take(size)
            .Select(row => new
            {
                row.Id,
                row.ProductId,
                row.ReferenceNo,
                row.Status,
                row.RowVersion,
                row.SubmittedAt,
                row.UpdatedAt,
                CanClaim = row.AssignedReviewerId == null
            }).ToArrayAsync(http.RequestAborted);
        var names = new Dictionary<Guid, string>();
        foreach (var id in rows.Select(row => row.ProductId).Distinct())
        {
            names[id] = (await products.Find(id, http.RequestAborted))?.Name ?? "Banking product";
        }
        return Results.Ok(rows.Select(row => new ReviewQueueItem(row.Id, row.ProductId, names[row.ProductId], row.ReferenceNo,
            row.Status, row.RowVersion, row.SubmittedAt, row.UpdatedAt, row.CanClaim)).ToArray());
    }

    public async Task<IResult> Detail(HttpContext http, Guid id)
    {
        var cancellation = http.RequestAborted;
        var app = await Assigned(id, SessionIdentity.From(http.User)!.UserId, cancellation);
        if (app is null || await products.Find(app.ProductId, cancellation) is not { } product ||
            await records.Latest(id, cancellation) is not { } snapshot)
        {
            return Results.NotFound();
        }
        var profile = snapshot.Profile;
        var request = app.Status == ApplicationStatus.InfoRequested ? await records.OpenRequest(id, cancellation) : null;
        return Results.Ok(new ReviewApplicationDetail(id, product.Id, product.Name, app.ReferenceNo, app.Status, app.RowVersion,
            app.SubmittedAt, app.DecidedAt, app.IncomeReviewRequired, JsonSerializer.Deserialize<JsonElement>(app.FormData),
            new ReviewedProfile(profile.FullName, profile.Email, profile.DateOfBirth, profile.Mobile, profile.AddressLine1,
                profile.AddressLine2, profile.City, profile.State, profile.PinCode, profile.PanLast4 is null ? null : $"******{profile.PanLast4}",
                profile.AadhaarLast4, profile.EmploymentType, profile.AnnualIncomeInr?.ToString("0.00", CultureInfo.InvariantCulture)), snapshot.Revision,
            await documentMetadata.List(id, cancellation), await records.History(id, cancellation),
            request is null ? null : ApplicationRecords.Describe(request, app), ReviewRules.Rejection(app.RejectionReasonCode), app.DecisionNote));
    }

    public Task<IResult> Claim(HttpContext http, Guid id, ReviewCommand input) => Mutate(http, id, input.CommandId, input.RowVersion,
        "APPLICATION_CLAIMED", input, async (app, actor, cancellation) =>
        {
            if (app.AssignedReviewerId is not null || app.Status is not (ApplicationStatus.Submitted or ApplicationStatus.InfoRequested))
            {
                return Error(409, "APPLICATION_STATE_INVALID");
            }
            var previous = app.Status;
            app.AssignedReviewerId = actor.UserId;
            if (previous == ApplicationStatus.Submitted)
            {
                app.Status = ApplicationStatus.UnderReview;
            }
            Touch(app);
            await records.Transition(http, actor, app, previous, "APPLICATION_CLAIMED", "Reviewer assigned", "A reviewer is assigned to your application.");
            return null;
        }, allowQueue: true);

    public Task<IResult> Release(HttpContext http, Guid id, ReviewCommand input) => Mutate(http, id, input.CommandId, input.RowVersion,
        "APPLICATION_RELEASED", input, async (app, actor, cancellation) =>
        {
            if (app.Status != ApplicationStatus.UnderReview || await records.OpenRequest(id, cancellation) is not null)
            {
                return Error(409, "APPLICATION_STATE_INVALID");
            }
            app.Status = ApplicationStatus.Submitted;
            app.AssignedReviewerId = null;
            Touch(app);
            await records.Transition(http, actor, app, ApplicationStatus.UnderReview, "APPLICATION_RELEASED", "Application queued", "Your application returned to the review queue.");
            return null;
        });

    public Task<IResult> RequestInfo(HttpContext http, Guid id, RequestApplicationInformation input) => Mutate(http, id, input.CommandId,
        input.RowVersion, "APPLICATION_INFO_REQUESTED", input, async (app, actor, cancellation) =>
        {
            if (app.Status != ApplicationStatus.UnderReview || await records.OpenRequest(id, cancellation) is not null)
            {
                return Error(409, "APPLICATION_STATE_INVALID");
            }
            if (input.Message is not { Length: <= 500 } || string.IsNullOrWhiteSpace(input.Message) ||
                input.Message.Any(value => char.IsControl(value) && value is not ('\n' or '\r' or '\t')) ||
                input.RequestedFields is not { Length: <= 30 } fields || input.RequestedDocumentTypes is not { Length: <= 10 } types ||
                fields.Length + types.Length == 0 || fields.Distinct(StringComparer.Ordinal).Count() != fields.Length ||
                types.Distinct(StringComparer.Ordinal).Count() != types.Length)
            {
                return Error(400, "INFO_REQUEST_INVALID");
            }
            var product = await products.Find(app.ProductId, cancellation);
            if (product is null)
            {
                return Results.NotFound();
            }
            var available = ReviewRules.ProfileFields.Concat(product.FormSchema.Fields.Select(field => $"form.{field.Name}"))
                .ToHashSet(StringComparer.Ordinal);
            if (fields.Any(field => !available.Contains(field)) || types.Any(type => !product.RequiredDocuments.Any(doc => doc.DocumentType == type)))
            {
                return Error(400, "INFO_REQUEST_INVALID");
            }
            var readiness = await documents.Readiness(id, cancellation);
            if (product.RequiredDocuments.Where(doc => doc.IsMandatory && !types.Contains(doc.DocumentType)).Any(doc =>
                !readiness.Any(row => row.DocumentType == doc.DocumentType && row.IsCurrent && row.Status is KycStatus.Clean or KycStatus.Verified)))
            {
                return Error(409, "INFO_REQUEST_INCLUDE_REQUIRED_DOCUMENTS");
            }
            var baselines = types.ToDictionary(type => type,
                type => readiness.Where(row => row.DocumentType == type).Select(row => row.AttemptNo).DefaultIfEmpty(0).Max());
            if (baselines.Values.Any(attempt => attempt >= 3))
            {
                return Error(409, "DOCUMENT_ATTEMPTS_EXHAUSTED");
            }

            var now = clock.GetUtcNow();
            db.ApplicationInfoRequests.Add(new ApplicationInfoRequest
            {
                Id = Guid.NewGuid(),
                ApplicationId = id,
                RequestedBy = actor.UserId,
                Message = input.Message.Trim(),
                RequestedFields = fields,
                RequestedDocumentTypes = types,
                DocumentBaselines = JsonSerializer.Serialize(baselines),
                CreatedAt = now,
            });
            app.Status = ApplicationStatus.InfoRequested;
            app.ExpiresAt = now.AddDays(30);
            Touch(app);
            await records.Transition(http, actor, app, ApplicationStatus.UnderReview, "APPLICATION_INFO_REQUESTED", "Additional information requested",
                "Open your application to review the requested corrections.", await CustomerEmail(app, cancellation));
            return null;
        });

    public Task<IResult> Decide(HttpContext http, Guid id, ReviewDecision input) => Mutate(http, id, input.CommandId, input.RowVersion,
        "APPLICATION_DECIDED", input, async (app, actor, cancellation) =>
        {
            if (app.Status != ApplicationStatus.UnderReview || await records.OpenRequest(id, cancellation) is not null)
            {
                return Error(409, "APPLICATION_STATE_INVALID");
            }
            var approved = input.Decision == ApplicationStatus.Approved;
            var rejection = ReviewRules.Rejection(input.ReasonCode);
            if (input.Note is { Length: > 500 } || (approved ? input.ReasonCode is not null : input.Decision != ApplicationStatus.Rejected || rejection is null))
            {
                return Error(400, "REVIEW_DECISION_INVALID");
            }
            if (approved)
            {
                var product = await products.Find(app.ProductId, cancellation);
                if (product is null)
                {
                    return Results.NotFound();
                }
                var readiness = await documents.Readiness(id, cancellation);
                if (product.RequiredDocuments.Where(doc => doc.IsMandatory).Any(doc =>
                    !readiness.Any(row => row.DocumentType == doc.DocumentType && row.IsCurrent && row.Status == KycStatus.Verified)))
                {
                    return Error(409, "KYC_VERIFICATION_REQUIRED");
                }
            }
            app.Status = input.Decision;
            app.DecidedAt = clock.GetUtcNow();
            app.ExpiresAt = null;
            app.RejectionReasonCode = rejection?.Code;
            app.DecisionNote = ProfileRules.Optional(input.Note);
            Touch(app);
            await records.Transition(http, actor, app, ApplicationStatus.UnderReview, approved ? "APPLICATION_APPROVED" : "APPLICATION_REJECTED",
                approved ? "Application approved" : "Application rejected", approved ? "Your application has been approved." : rejection!.Label,
                await CustomerEmail(app, cancellation));
            return null;
        });

    public async Task<IResult> RevealPan(HttpContext http, Guid id)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        var app = await Assigned(id, actor.UserId, cancellation);
        if (app is not { Status: ApplicationStatus.UnderReview or ApplicationStatus.InfoRequested })
        {
            return Results.NotFound();
        }
        if (!await sessions.HasRecentStepUp(actor))
        {
            return Error(403, "STEP_UP_REQUIRED");
        }
        if (await records.Latest(id, cancellation) is not { Profile.PanEncrypted: { } protectedPan })
        {
            return Results.NotFound();
        }
        await audit.AppendAsync("APPLICATION_PAN_REVEALED", "APPLICATION", id, actor.UserId, actor.Role,
            http.TraceIdentifier, http.Connection.RemoteIpAddress?.ToString());
        return Results.Ok(new RevealedPan(pan.RevealSnapshot(app.CustomerId, protectedPan)));
    }

    private async Task<IResult> Mutate<T>(HttpContext http, Guid id, Guid commandId, long version, string action, T input,
        Func<BankingApplication, SessionIdentity, CancellationToken, Task<IResult?>> change, bool allowQueue = false)
    {
        if (commandId == Guid.Empty)
        {
            return Error(400, "COMMAND_ID_REQUIRED");
        }
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        var fingerprint = Fingerprint(action, new { id, input });
        var reply = await commands.Find(actor.UserId, commandId, cancellation);
        if (reply is not null && reply.Fingerprint != fingerprint)
        {
            return Error(409, "COMMAND_REUSED");
        }
        var app = await db.Applications.SingleOrDefaultAsync(row => row.Id == id &&
            (row.AssignedReviewerId == actor.UserId && row.Status != ApplicationStatus.Withdrawn ||
                (allowQueue || reply != null) && row.AssignedReviewerId == null &&
                (row.Status == ApplicationStatus.Submitted || row.Status == ApplicationStatus.InfoRequested)), cancellation);
        if (app is null)
        {
            return Results.NotFound();
        }
        if (reply is not null)
        {
            return Results.Ok(new ReviewMutation(id, app.Status, app.RowVersion));
        }
        if (version != app.RowVersion)
        {
            return Error(409, "APPLICATION_CHANGED");
        }
        if (await change(app, actor, cancellation) is { } error)
        {
            return error;
        }
        commands.Record(actor.UserId, commandId, fingerprint, id);
        return Results.Ok(new ReviewMutation(id, app.Status, app.RowVersion));
    }

    private Task<BankingApplication?> Assigned(Guid id, Guid reviewer, CancellationToken cancellation) => db.Applications.AsNoTracking()
        .SingleOrDefaultAsync(row => row.Id == id && row.AssignedReviewerId == reviewer &&
            (row.Status == ApplicationStatus.UnderReview || row.Status == ApplicationStatus.InfoRequested ||
                row.Status == ApplicationStatus.Approved || row.Status == ApplicationStatus.Rejected), cancellation);

    private async Task<string?> CustomerEmail(BankingApplication app, CancellationToken cancellation) =>
        await profiles.Get(app.CustomerId, cancellation) is { EmailUpdatesEnabled: true } profile ? profile.Email : null;

    private void Touch(BankingApplication app)
    {
        app.UpdatedAt = clock.GetUtcNow();
        app.RowVersion++;
    }
}
