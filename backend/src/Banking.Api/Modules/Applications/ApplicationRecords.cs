using System.Text.Json;
using Banking.Api.Modules.Audit;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Notifications;
using Banking.Api.Modules.Profiles;
using Banking.Api.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Applications;

internal sealed record SnapshotRevision(int Revision, ApplicationProfileFacts Profile);
internal sealed record OpenInformation(Guid Id, string Message, string[] RequestedFields, string[] RequestedDocumentTypes,
    string[] CompletedFormFields, DateTimeOffset CreatedAt, bool WaitingForReviewer);

internal sealed class ApplicationRecords(PortalDbContext db, IDataProtectionProvider keys, IApplicationNotifications notifications,
    IAuditTrail audit, TimeProvider clock)
{
    public async Task<SnapshotRevision?> Latest(Guid appId, CancellationToken cancellation)
    {
        var row = await db.ApplicationSnapshots.AsNoTracking().Where(item => item.ApplicationId == appId)
            .OrderByDescending(item => item.Revision).FirstOrDefaultAsync(cancellation);
        return row is null ? null : new(row.Revision,
            JsonSerializer.Deserialize<ApplicationProfileFacts>(Protection(appId).Unprotect(row.ProtectedProfileData))!);
    }

    public void Capture(BankingApplication app, ApplicationProfileFacts profile, int revision, Guid actorId) =>
        db.ApplicationSnapshots.Add(new ApplicationSnapshot
        {
            Id = Guid.NewGuid(),
            ApplicationId = app.Id,
            ActorId = actorId,
            Revision = revision,
            CreatedAt = clock.GetUtcNow(),
            ProtectedProfileData = Protection(app.Id).Protect(JsonSerializer.Serialize(profile)),
        });

    public Task<ApplicationInfoRequest?> OpenRequest(Guid applicationId, CancellationToken cancellation) => db.ApplicationInfoRequests
        .SingleOrDefaultAsync(row => row.ApplicationId == applicationId && row.ResolvedAt == null, cancellation);

    public Task<ApplicationHistory[]> History(Guid applicationId, CancellationToken cancellation) => db.ApplicationHistory.AsNoTracking()
        .Where(row => row.ApplicationId == applicationId).OrderBy(row => row.CreatedAt).ThenBy(row => row.Id)
        .Select(row => new ApplicationHistory(row.FromStatus, row.ToStatus, row.ActorRole, row.CreatedAt)).ToArrayAsync(cancellation);

    public Task Transition(HttpContext http, SessionIdentity actor, BankingApplication app, string? previous, string action,
        string title, string body, string? email = null) =>
        Transition(app, previous, action, title, body, actor.UserId, actor.Role, http.TraceIdentifier,
            http.Connection.RemoteIpAddress?.ToString(), email);

    public async Task Transition(BankingApplication app, string? previous, string action, string title, string body,
        Guid? actorId, string actorRole, string correlationId, string? ip = null, string? email = null)
    {
        var history = new ApplicationTransition
        {
            Id = Guid.NewGuid(),
            ApplicationId = app.Id,
            FromStatus = previous,
            ToStatus = app.Status,
            ActorId = actorId,
            ActorRole = actorRole,
            Reason = action,
            CreatedAt = clock.GetUtcNow(),
        };
        db.ApplicationHistory.Add(history);
        notifications.Queue(app.CustomerId, app.Id, app.ReferenceNo, action, title, body, $"application:{history.Id:N}", email);
        await audit.AppendAsync(action, "APPLICATION", app.Id, actorId, actorRole, correlationId, ip);
    }

    public static OpenInformation Describe(ApplicationInfoRequest request, BankingApplication app) =>
        new(request.Id, request.Message, request.RequestedFields, request.RequestedDocumentTypes, request.CompletedFormFields,
            request.CreatedAt, app.AssignedReviewerId is null);

    private IDataProtector Protection(Guid id) => keys.CreateProtector("Banking.ApplicationProfile.v1", id.ToString("N"));
}
