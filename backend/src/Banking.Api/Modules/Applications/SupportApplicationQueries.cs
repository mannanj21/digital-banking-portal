using Banking.Api.Modules.Documents;
using Banking.Api.Modules.Products;
using Banking.Api.Modules.Profiles;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Applications;

internal sealed record SupportApplication(Guid Id, string ReferenceNo, string ProductName, string Status,
    DateTimeOffset CreatedAt, DateTimeOffset? SubmittedAt, DateTimeOffset? DecidedAt, string? RejectionCode);
internal sealed record SupportApplicationDetails(SupportApplication Application, SupportDocument[] Documents,
    string[] RequestedDocumentTypes, bool InformationRequested, SubmissionBlocker[] SubmissionBlockers);
internal sealed record SupportDocument(string DocumentType, string Status);
internal sealed record ReviewApplicationAssignment(string Status, Guid? ReviewerId);
internal sealed record AssistantApplication(SupportApplication Summary, string ProductCode, long Version,
    AssistantDocument[] Documents, bool InfoOpen, SubmissionBlocker[]? Blockers = null, string[]? RequestedDocumentTypes = null,
    string[]? RequestedFields = null, string? PublicCorrectionMessage = null, ApplicationHistory[]? RecentHistory = null);
internal sealed record AssistantDocument(string Type, string Status, bool ReplacementPermitted, bool CanAttempt, bool Required = true);
internal sealed record SubmissionBlocker(string Code, string Label);

internal interface ISupportApplications
{
    Task<SupportApplication?> Find(Guid customer, Guid id, CancellationToken cancellation);
    Task<SupportApplication[]> List(Guid customer, int page, CancellationToken cancellation);
    Task<SupportApplicationDetails?> Details(Guid customer, Guid id, CancellationToken cancellation);
    Task<ReviewApplicationAssignment?> Assignment(Guid id, CancellationToken cancellation);
    IQueryable<Guid> ReviewableIds(Guid reviewer, bool includePool);
    Task<AssistantApplication?> ForAssistant(Guid customer, Guid id, CancellationToken cancellation, bool includeReviewContext = true);
    Task<string[]> ApprovedProducts(Guid customer, CancellationToken cancellation);
}

internal sealed class SupportApplicationQueries(PortalDbContext db, IProductDefinitions products,
    IApplicationDocuments documents, ApplicationRecords records, IApplicationProfiles profiles, TimeProvider clock) : ISupportApplications
{
    public async Task<SupportApplication?> Find(Guid customer, Guid id, CancellationToken cancellation) =>
        await db.Applications.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.CustomerId == customer, cancellation)
            is { } application ? await Describe(application, cancellation) : null;

    public async Task<SupportApplication[]> List(Guid customer, int page, CancellationToken cancellation)
    {
        var rows = await db.Applications.AsNoTracking().Where(row => row.CustomerId == customer)
            .OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Id).Skip((Math.Clamp(page, 1, 1000) - 1) * 25)
            .Take(25).ToArrayAsync(cancellation);
        var output = new List<SupportApplication>(rows.Length);
        foreach (var row in rows)
        {
            output.Add(await Describe(row, cancellation));
        }
        return output.ToArray();
    }

    public async Task<SupportApplicationDetails?> Details(Guid customer, Guid id, CancellationToken cancellation)
    {
        var context = await ForAssistant(customer, id, cancellation, includeReviewContext: false);
        return context is null ? null : new(context.Summary,
            context.Documents.Select(doc => new SupportDocument(doc.Type, doc.Status)).ToArray(),
            context.RequestedDocumentTypes ?? [], context.InfoOpen, context.Blockers ?? []);
    }

    public Task<ReviewApplicationAssignment?> Assignment(Guid id, CancellationToken cancellation) => db.Applications
        .Where(row => row.Id == id).Select(row => new ReviewApplicationAssignment(row.Status, row.AssignedReviewerId))
        .SingleOrDefaultAsync(cancellation);

    public IQueryable<Guid> ReviewableIds(Guid reviewer, bool includePool) => db.Applications
        .Where(row => row.AssignedReviewerId == reviewer ||
            includePool && row.AssignedReviewerId == null && row.Status == ApplicationStatus.Submitted).Select(row => row.Id);

    public async Task<AssistantApplication?> ForAssistant(Guid customer, Guid id, CancellationToken cancellation, bool includeReviewContext = true)
    {
        var app = await db.Applications.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.CustomerId == customer, cancellation);
        if (app is null || await products.Find(app.ProductId, cancellation) is not { } product)
        {
            return null;
        }
        var request = app.Status == ApplicationStatus.InfoRequested ? await records.OpenRequest(id, cancellation) : null;
        var readiness = await documents.Readiness(id, cancellation);
        var current = ApplicationSupportState.DocumentSlots(product.RequiredDocuments, readiness, app.Status, request?.RequestedDocumentTypes ?? []);
        var profile = await profiles.Get(customer, cancellation);
        if (request is not null && profile is not null && await records.Latest(id, cancellation) is { } snapshot)
            profile = ReviewRules.ApplyProfileFields(snapshot.Profile, profile, request.RequestedFields);
        var blockers = ApplicationSupportState.Blockers(app, product, current, readiness, profile, request, clock.GetUtcNow());
        var history = includeReviewContext ? await db.ApplicationHistory.AsNoTracking().Where(row => row.ApplicationId == id)
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(10)
            .Select(row => new ApplicationHistory(row.FromStatus, row.ToStatus, row.ActorRole, row.CreatedAt)).ToArrayAsync(cancellation) : [];
        Array.Reverse(history);
        return new(new(app.Id, app.ReferenceNo, product.Name, app.Status, app.CreatedAt, app.SubmittedAt, app.DecidedAt,
            app.RejectionReasonCode), product.Code, app.RowVersion, current, request is not null, blockers, request?.RequestedDocumentTypes ?? [],
            request?.RequestedFields, includeReviewContext ? request?.Message : null, history);
    }

    public async Task<string[]> ApprovedProducts(Guid customer, CancellationToken cancellation)
    {
        var ids = await db.Applications.Where(row => row.CustomerId == customer && row.Status == ApplicationStatus.Approved)
            .Select(row => row.ProductId).Distinct().ToArrayAsync(cancellation);
        var codes = new List<string>();
        foreach (var id in ids)
        {
            if (await products.Find(id, cancellation) is { } product)
            {
                codes.Add(product.Code);
            }
        }
        return codes.Order(StringComparer.Ordinal).ToArray();
    }

    private async Task<SupportApplication> Describe(BankingApplication app, CancellationToken cancellation) =>
        new(app.Id, app.ReferenceNo, (await products.Find(app.ProductId, cancellation))?.Name ?? "Banking product",
            app.Status, app.CreatedAt, app.SubmittedAt, app.DecidedAt, app.RejectionReasonCode);
}
