using System.Text.Json;
using Banking.Api.Foundation;
using Banking.Api.Modules.Audit;
using Banking.Api.Modules.Documents;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Notifications;
using Banking.Api.Modules.Products;
using Banking.Api.Modules.Profiles;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static Banking.Api.Foundation.WorkflowCommands;

namespace Banking.Api.Modules.Applications;

internal sealed record CreateDraft(Guid CommandId, Guid ProductId, JsonElement FormData);
internal sealed record UpdateDraft(Guid CommandId, long RowVersion, JsonElement FormData);
internal sealed record SubmitDraft(Guid CommandId, long RowVersion);
internal sealed record ResubmitApplication(Guid CommandId, long RowVersion, string[]? ConfirmedProfileFields);
internal sealed record WithdrawApplication(Guid CommandId, long RowVersion, bool Confirmed);
internal sealed record ApplicationSummary(Guid Id, Guid ProductId, string ProductName, string ReferenceNo, string Status,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? SubmittedAt);
internal sealed record ProfileSummary(string FullName, string Email, string? MaskedPan, bool IsComplete);
internal sealed record ApplicationHistory(string? FromStatus, string ToStatus, string ActorRole, DateTimeOffset CreatedAt);
internal sealed record ApplicationDetail(Guid Id, Guid ProductId, string ProductName, string ReferenceNo, string Status,
    long RowVersion, JsonElement FormData, ProfileSummary? Profile, bool KycPending, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, DateTimeOffset? SubmittedAt, ApplicationHistory[] History,
    OpenInformation? InformationRequest, PublicRejection? Rejection, DateTimeOffset? DecidedAt);
internal sealed record DocumentApplication(Guid Id, Guid CustomerId, Guid ProductId, string Status, string ReferenceNo);

internal interface IDocumentApplications
{
    Task<DocumentApplication?> FindOwned(Guid id, Guid customerId, CancellationToken cancellationToken);
    Task<DocumentApplication?> FindForScan(Guid id, CancellationToken cancellationToken);
    Task<bool> CanEdit(DocumentApplication app, string documentType, CancellationToken cancellationToken);
    Task TouchDraft(Guid id, CancellationToken cancellationToken);
}

internal sealed class DocumentApplications(PortalDbContext db, TimeProvider clock) : IDocumentApplications, IReviewDocumentApplications
{
    public Task<DocumentApplication?> FindOwned(Guid id, Guid customerId, CancellationToken cancellationToken) =>
        Scope(db.Applications.Where(app => app.Id == id && app.CustomerId == customerId)).SingleOrDefaultAsync(cancellationToken);

    public Task<DocumentApplication?> FindForScan(Guid id, CancellationToken cancellationToken) =>
        Scope(db.Applications.Where(app => app.Id == id)).SingleOrDefaultAsync(cancellationToken);

    public Task<bool> CanEdit(DocumentApplication app, string documentType, CancellationToken cancellationToken) =>
        app.Status == ApplicationStatus.Draft ? Task.FromResult(true) : app.Status != ApplicationStatus.InfoRequested ? Task.FromResult(false) :
        db.ApplicationInfoRequests.AnyAsync(request => request.ApplicationId == app.Id && request.ResolvedAt == null &&
            request.RequestedDocumentTypes.Contains(documentType), cancellationToken);

    public Task<ReviewDocumentAccess?> FindAssigned(Guid id, Guid reviewerId, CancellationToken cancellationToken) =>
        db.Applications.AsNoTracking().Where(app => app.Id == id && app.AssignedReviewerId == reviewerId &&
                (app.Status == ApplicationStatus.UnderReview || app.Status == ApplicationStatus.InfoRequested))
            .Select(app => new ReviewDocumentAccess(app.Id, app.Status, app.RowVersion)).SingleOrDefaultAsync(cancellationToken);

    public async Task<long> TouchReviewedDocument(Guid id, CancellationToken cancellationToken)
    {
        var app = (await db.Applications.FindAsync([id], cancellationToken))!;
        app.RowVersion++;
        app.UpdatedAt = clock.GetUtcNow();
        return app.RowVersion;
    }

    public async Task TouchDraft(Guid id, CancellationToken cancellationToken)
    {
        var app = await db.Applications.FindAsync([id], cancellationToken);
        if (app is { Status: ApplicationStatus.Draft or ApplicationStatus.InfoRequested })
        {
            app.UpdatedAt = clock.GetUtcNow();
            if (app.Status == ApplicationStatus.Draft)
            {
                app.ExpiresAt = app.UpdatedAt.AddDays(30);
            }
        }
    }

    private static IQueryable<DocumentApplication> Scope(IQueryable<BankingApplication> query) => query.AsNoTracking()
        .Select(app => new DocumentApplication(app.Id, app.CustomerId, app.ProductId, app.Status, app.ReferenceNo));
}

internal sealed class ApplicationWorkflows(PortalDbContext db, IProductDefinitions products, IApplicationProfiles profiles,
    IApplicationDocuments documents, IApplicationNotifications notifications, IAuditTrail audit, WorkflowCommands commands,
    ApplicationRecords records, TimeProvider clock)
{
    public async Task<IResult> Create(HttpContext http, CreateDraft input)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        if (input.CommandId == Guid.Empty)
        {
            return Error(400, "COMMAND_ID_REQUIRED");
        }
        var fingerprint = Fingerprint("CREATE_DRAFT", new { input.ProductId, formData = input.FormData.ValueKind == JsonValueKind.Undefined ? null : input.FormData.GetRawText() });
        if (await commands.Find(actor.UserId, input.CommandId, cancellation) is { } receipt)
        {
            return await Replay(actor, receipt, fingerprint, cancellation, created: true);
        }
        var product = await products.Find(input.ProductId, cancellation);
        if (product is null)
        {
            return Results.NotFound();
        }
        var errors = ProductFormValidation.Validate(product.FormSchema, input.FormData, requireComplete: false);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }
        if (await db.Applications.AnyAsync(app => app.CustomerId == actor.UserId && app.ProductId == product.Id &&
            (app.Status == ApplicationStatus.Draft || app.Status == ApplicationStatus.Submitted ||
                app.Status == ApplicationStatus.UnderReview || app.Status == ApplicationStatus.InfoRequested), cancellation))
        {
            return Error(409, "ACTIVE_APPLICATION_EXISTS");
        }

        var number = await db.Database.SqlQueryRaw<long>("SELECT nextval('application_reference_number') AS \"Value\"")
            .SingleAsync(cancellation);
        var now = clock.GetUtcNow();
        var app = new BankingApplication
        {
            Id = Guid.NewGuid(),
            CustomerId = actor.UserId,
            ProductId = product.Id,
            ReferenceNo = $"APP-{ProfileRules.IndiaDate(now).Year}-{number:D6}",
            FormData = input.FormData.GetRawText(),
            CreatedAt = now,
            UpdatedAt = now,
            ExpiresAt = now.AddDays(30),
        };
        db.Applications.Add(app);
        commands.Record(actor.UserId, input.CommandId, fingerprint, app.Id);
        await records.Transition(http, actor, app, null, "DRAFT_CREATED", "Draft created", "Your application draft is ready to edit.");
        return Results.Created($"/api/v1/applications/{app.Id}", await Detail(app, product, cancellation));
    }

    public async Task<IResult> Update(HttpContext http, Guid id, UpdateDraft input)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        if (input.CommandId == Guid.Empty)
        {
            return Error(400, "COMMAND_ID_REQUIRED");
        }
        var fingerprint = Fingerprint("UPDATE_DRAFT", new { id, input.RowVersion, formData = input.FormData.ValueKind == JsonValueKind.Undefined ? null : input.FormData.GetRawText() });
        if (await commands.Find(actor.UserId, input.CommandId, cancellation) is { } receipt)
        {
            return await Replay(actor, receipt, fingerprint, cancellation);
        }
        var app = await FindOwned(actor.UserId, id, cancellation);
        if (app is null)
        {
            return Results.NotFound();
        }
        if (Check(app, input.RowVersion, app.Status is ApplicationStatus.Draft or ApplicationStatus.InfoRequested) is { } conflict)
        {
            return conflict;
        }
        var product = await products.Find(app.ProductId, cancellation);
        if (product is null)
        {
            return Results.NotFound();
        }
        var data = input.FormData;
        ApplicationInfoRequest? information = null;
        string[] edits = [];
        if (app.Status == ApplicationStatus.InfoRequested)
        {
            information = await records.OpenRequest(id, cancellation);
            if (information is null || data.ValueKind != JsonValueKind.Object)
            {
                return Error(409, "REQUESTED_FIELDS_ONLY");
            }
            edits = data.EnumerateObject().Select(field => field.Name).ToArray();
            if (edits.Length == 0 || edits.Distinct(StringComparer.Ordinal).Count() != edits.Length ||
                edits.Any(field => !information.RequestedFields.Contains($"form.{field}", StringComparer.Ordinal)))
            {
                return Error(409, "REQUESTED_FIELDS_ONLY");
            }
            var merged = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(app.FormData)!;
            foreach (var field in data.EnumerateObject())
            {
                if (field.Value.ValueKind == JsonValueKind.Null)
                {
                    merged.Remove(field.Name);
                }
                else
                {
                    merged[field.Name] = field.Value;
                }
            }
            data = JsonSerializer.SerializeToElement(merged);
        }
        var errors = ProductFormValidation.Validate(product.FormSchema, data, requireComplete: false);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }
        app.FormData = data.GetRawText();
        app.UpdatedAt = clock.GetUtcNow();
        if (information is not null)
        {
            information.CompletedFormFields = information.CompletedFormFields.Union(edits.Select(field => $"form.{field}"), StringComparer.Ordinal).ToArray();
        }
        else
        {
            app.ExpiresAt = app.UpdatedAt.AddDays(30);
        }
        app.RowVersion++;
        commands.Record(actor.UserId, input.CommandId, fingerprint, app.Id);
        await audit.AppendAsync(information is null ? "DRAFT_UPDATED" : "REQUESTED_FIELDS_UPDATED", "APPLICATION", app.Id, actor.UserId, actor.Role,
            http.TraceIdentifier, http.Connection.RemoteIpAddress?.ToString());
        return Results.Ok(await Detail(app, product, cancellation));
    }

    public async Task<IResult> Submit(HttpContext http, Guid id, SubmitDraft input)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        if (input.CommandId == Guid.Empty)
        {
            return Error(400, "COMMAND_ID_REQUIRED");
        }
        var fingerprint = Fingerprint("SUBMIT_DRAFT", new { id, input.RowVersion });
        if (await commands.Find(actor.UserId, input.CommandId, cancellation) is { } receipt)
        {
            return await Replay(actor, receipt, fingerprint, cancellation);
        }
        var app = await FindOwned(actor.UserId, id, cancellation);
        if (app is null)
        {
            return Results.NotFound();
        }
        if (Check(app, input.RowVersion, app.Status == ApplicationStatus.Draft) is { } conflict)
        {
            return conflict;
        }
        var product = await products.Find(app.ProductId, cancellation);
        if (product is null)
        {
            return Results.NotFound();
        }
        var errors = ProductFormValidation.Validate(product.FormSchema, ReadForm(app));
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }
        var profile = await profiles.Get(actor.UserId, cancellation);
        if (profile is not { IsComplete: true, DateOfBirth: { } birthDate })
        {
            return Error(409, "PROFILE_INCOMPLETE");
        }
        var now = clock.GetUtcNow();
        if (birthDate > ProfileRules.IndiaDate(now).AddYears(-product.Eligibility.MinimumAge))
        {
            return Error(409, "AGE_NOT_ELIGIBLE");
        }
        if (!await documents.RequiredClean(app.Id, product.RequiredDocuments, cancellation))
        {
            return Error(409, "KYC_PENDING");
        }

        app.IncomeReviewRequired = product.Eligibility.IncomeReviewThresholdInr is { } threshold && profile.AnnualIncomeInr < threshold;
        app.Status = ApplicationStatus.Submitted;
        app.SubmittedAt = now;
        app.UpdatedAt = now;
        app.ExpiresAt = null;
        app.RowVersion++;
        records.Capture(app, profile, 1, actor.UserId);
        commands.Record(actor.UserId, input.CommandId, fingerprint, app.Id);
        await records.Transition(http, actor, app, ApplicationStatus.Draft, "APPLICATION_SUBMITTED", "Application submitted",
            "Your application has been submitted for review.", profile.EmailUpdatesEnabled ? profile.Email : null);
        return Results.Ok(await Detail(app, product, cancellation));
    }

    public async Task<IResult> Resubmit(HttpContext http, Guid id, ResubmitApplication input)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        if (input.CommandId == Guid.Empty)
        {
            return Error(400, "COMMAND_ID_REQUIRED");
        }
        var fingerprint = Fingerprint("RESUBMIT_APPLICATION", new { id, input });
        if (await commands.Find(actor.UserId, input.CommandId, cancellation) is { } receipt)
        {
            return await Replay(actor, receipt, fingerprint, cancellation);
        }
        var app = await FindOwned(actor.UserId, id, cancellation);
        if (app is null)
        {
            return Results.NotFound();
        }
        if (Check(app, input.RowVersion, app.Status == ApplicationStatus.InfoRequested) is { } conflict)
        {
            return conflict;
        }
        if (app.AssignedReviewerId is not { } reviewer)
        {
            return Error(409, "REVIEW_REASSIGNMENT_PENDING");
        }
        if (await records.OpenRequest(id, cancellation) is not { } information || await records.Latest(id, cancellation) is not { } snapshot ||
            await profiles.Get(actor.UserId, cancellation) is not { } live || await products.Find(app.ProductId, cancellation) is not { } product)
        {
            return Error(409, "REQUESTED_INFORMATION_PENDING");
        }
        var profileFields = information.RequestedFields.Where(field => field.StartsWith("profile.", StringComparison.Ordinal)).ToArray();
        var confirmed = input.ConfirmedProfileFields ?? [];
        if (confirmed.Length != profileFields.Length || !profileFields.ToHashSet(StringComparer.Ordinal).SetEquals(confirmed) ||
            information.RequestedFields.Any(field => field.StartsWith("form.", StringComparison.Ordinal) &&
                !information.CompletedFormFields.Contains(field, StringComparer.Ordinal)))
        {
            return Error(409, "REQUESTED_INFORMATION_PENDING");
        }
        var revised = ReviewRules.ApplyProfileFields(snapshot.Profile, live, profileFields);
        if (!ReviewRules.Complete(revised))
        {
            return Error(409, "PROFILE_INCOMPLETE");
        }
        var now = clock.GetUtcNow();
        if (revised.DateOfBirth!.Value > ProfileRules.IndiaDate(now).AddYears(-product.Eligibility.MinimumAge))
        {
            return Error(409, "AGE_NOT_ELIGIBLE");
        }
        var errors = ProductFormValidation.Validate(product.FormSchema, ReadForm(app));
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }
        var baselines = JsonSerializer.Deserialize<Dictionary<string, int>>(information.DocumentBaselines)!;
        var readiness = await documents.Readiness(id, cancellation);
        if (baselines.Any(baseline => !readiness.Any(row => row.IsCurrent && row.DocumentType == baseline.Key &&
                row.AttemptNo > baseline.Value && row.Status == KycStatus.Clean)) ||
            !await documents.RequiredClean(id, product.RequiredDocuments, cancellation))
        {
            return Error(409, "KYC_PENDING");
        }

        records.Capture(app, revised with { IsComplete = true }, snapshot.Revision + 1, actor.UserId);
        information.ResolvedAt = now;
        app.IncomeReviewRequired = product.Eligibility.IncomeReviewThresholdInr is { } threshold && revised.AnnualIncomeInr < threshold;
        app.Status = ApplicationStatus.UnderReview;
        app.RowVersion++;
        app.UpdatedAt = now;
        app.ExpiresAt = null;
        commands.Record(actor.UserId, input.CommandId, fingerprint, app.Id);
        notifications.Queue(reviewer, id, app.ReferenceNo, "APPLICATION_RESUBMITTED", "Application resubmitted",
            "The customer provided the requested information.", $"review-resubmit:{information.Id:N}");
        await records.Transition(http, actor, app, ApplicationStatus.InfoRequested, "APPLICATION_RESUBMITTED", "Application resubmitted",
            "Your corrections were sent to the reviewer.");
        return Results.Ok(await Detail(app, product, cancellation));
    }

    public async Task<IResult> Withdraw(HttpContext http, Guid id, WithdrawApplication input)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        if (input.CommandId == Guid.Empty || !input.Confirmed)
        {
            return Error(400, "WITHDRAWAL_CONFIRMATION_REQUIRED");
        }
        var fingerprint = Fingerprint("WITHDRAW_APPLICATION", new { id, input.RowVersion });
        if (await commands.Find(actor.UserId, input.CommandId, cancellation) is { } receipt)
        {
            return await Replay(actor, receipt, fingerprint, cancellation);
        }
        var app = await FindOwned(actor.UserId, id, cancellation);
        if (app is null)
        {
            return Results.NotFound();
        }
        if (Check(app, input.RowVersion, ApplicationStatus.IsActive(app.Status)) is { } conflict)
        {
            return conflict;
        }
        var product = await products.Find(app.ProductId, cancellation);
        if (product is null)
        {
            return Results.NotFound();
        }
        var previous = app.Status;
        app.Status = ApplicationStatus.Withdrawn;
        app.UpdatedAt = clock.GetUtcNow();
        app.ExpiresAt = null;
        app.RowVersion++;
        commands.Record(actor.UserId, input.CommandId, fingerprint, app.Id);
        await records.Transition(http, actor, app, previous, "APPLICATION_WITHDRAWN", "Application withdrawn", "You withdrew your application.");
        return Results.Ok(await Detail(app, product, cancellation));
    }

    public async Task<IResult> Get(HttpContext http, Guid id)
    {
        http.Response.Headers.CacheControl = "no-store";
        var app = await FindOwned(SessionIdentity.From(http.User)!.UserId, id, http.RequestAborted);
        return app is not null && await products.Find(app.ProductId, http.RequestAborted) is { } product
            ? Results.Ok(await Detail(app, product, http.RequestAborted)) : Results.NotFound();
    }

    public async Task<ApplicationSummary[]> List(HttpContext http, int? page, int? pageSize)
    {
        http.Response.Headers.CacheControl = "no-store";
        var size = Math.Clamp(pageSize ?? 25, 1, 100);
        var offset = (Math.Clamp(page ?? 1, 1, 1000) - 1) * size;
        var customer = SessionIdentity.From(http.User)!.UserId;
        var rows = await db.Applications.AsNoTracking().Where(app => app.CustomerId == customer)
            .OrderByDescending(app => app.CreatedAt).ThenBy(app => app.Id).Skip(offset).Take(size).ToListAsync(http.RequestAborted);
        var names = new Dictionary<Guid, string>();
        foreach (var id in rows.Select(row => row.ProductId).Distinct())
        {
            names[id] = (await products.Find(id, http.RequestAborted))?.Name ?? "Banking product";
        }
        return rows.Select(app => new ApplicationSummary(app.Id, app.ProductId, names[app.ProductId], app.ReferenceNo, app.Status,
            app.CreatedAt, app.UpdatedAt, app.SubmittedAt)).ToArray();
    }

    private async Task<IResult> Replay(SessionIdentity actor, WorkflowCommand receipt, string fingerprint, CancellationToken cancellation, bool created = false)
    {
        if (receipt.Fingerprint != fingerprint)
        {
            return Error(409, "COMMAND_REUSED");
        }
        var app = await FindOwned(actor.UserId, receipt.ResultId, cancellation);
        if (app is null || await products.Find(app.ProductId, cancellation) is not { } product)
        {
            return Results.NotFound();
        }
        var detail = await Detail(app, product, cancellation);
        return created ? Results.Created($"/api/v1/applications/{app.Id}", detail) : Results.Ok(detail);
    }

    private Task<BankingApplication?> FindOwned(Guid owner, Guid id, CancellationToken cancellation) =>
        db.Applications.SingleOrDefaultAsync(app => app.CustomerId == owner && app.Id == id, cancellation);

    private async Task<ApplicationDetail> Detail(BankingApplication app, ProductDetail product, CancellationToken cancellation)
    {
        var snapshot = await records.Latest(app.Id, cancellation);
        var profile = snapshot?.Profile ?? await profiles.Get(app.CustomerId, cancellation);
        var summary = profile is null ? null : new ProfileSummary(profile.FullName, profile.Email,
            profile.PanLast4 is { } suffix ? $"******{suffix}" : null, profile.IsComplete);
        var history = await records.History(app.Id, cancellation);
        var request = app.Status == ApplicationStatus.InfoRequested ? await records.OpenRequest(app.Id, cancellation) : null;
        return new(app.Id, app.ProductId, product.Name, app.ReferenceNo, app.Status, app.RowVersion, ReadForm(app), summary,
            !await documents.RequiredClean(app.Id, product.RequiredDocuments, cancellation), app.CreatedAt, app.UpdatedAt, app.SubmittedAt, history,
            request is null ? null : ApplicationRecords.Describe(request, app), ReviewRules.Rejection(app.RejectionReasonCode), app.DecidedAt);
    }
    private static JsonElement ReadForm(BankingApplication app) => JsonSerializer.Deserialize<JsonElement>(app.FormData);
    private static IResult? Check(BankingApplication app, long version, bool allowed) => app.RowVersion != version
        ? Error(409, "APPLICATION_CHANGED") : allowed ? null : Error(409, "APPLICATION_STATE_INVALID");
}
