using Banking.Api.Persistence;
using Banking.Api.Modules.Identity;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Notifications;

internal sealed class PortalNotification
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Type { get; set; }
    public required string Title { get; set; }
    public required string Body { get; set; }
    public required string EntityType { get; set; }
    public Guid EntityId { get; set; }
    public bool IsRead { get; set; }
    public required string DedupeKey { get; set; }
    public bool EmailQueued { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal interface IApplicationNotifications
{
    void Queue(Guid customerId, Guid applicationId, string reference, string type, string title, string body,
        string dedupeKey, string? email = null);
    Task<bool> Exists(Guid userId, string dedupeKey, CancellationToken cancellation);
}

internal interface ISecurityNotifications
{
    void Queue(Guid userId, string type, string title, string body);
}

internal interface ITicketNotifications
{
    void Ticket(Guid userId, Guid ticketId, string reference, string type, string title, string body, string key, string? email = null);
}

internal sealed class ApplicationNotifications(PortalDbContext db, ISecurityMail mail, TimeProvider clock)
    : IApplicationNotifications, ISecurityNotifications, ITicketNotifications
{
    public Task<bool> Exists(Guid userId, string dedupeKey, CancellationToken cancellation) =>
        db.Notifications.AnyAsync(row => row.UserId == userId && row.DedupeKey == dedupeKey, cancellation);

    void ISecurityNotifications.Queue(Guid userId, string type, string title, string body) =>
        Add(userId, userId, "ACCOUNT", type, title, body, $"security:{Guid.NewGuid():N}", emailQueued: true);

    public void Queue(Guid customerId, Guid applicationId, string reference, string type, string title, string body,
        string dedupeKey, string? email = null) =>
        QueueUpdate(customerId, applicationId, "APPLICATION", $"/applications/{applicationId}", reference, type, title, body, dedupeKey, email);

    public void Ticket(Guid userId, Guid ticketId, string reference, string type, string title, string body, string key, string? email = null) =>
        QueueUpdate(userId, ticketId, "TICKET", $"/tickets/{ticketId}", reference, type, title, body, key, email);

    private void QueueUpdate(Guid customerId, Guid id, string entity, string path, string reference, string type, string title,
        string body, string dedupeKey, string? email)
    {
        Add(customerId, id, entity, type, title, body, dedupeKey, email is not null);
        if (email is not null)
        {
            mail.Queue(email, "An update is available in the banking portal", $"Sign in to view an update for {reference}.",
                path, preferenceUserId: customerId, dedupeKey: dedupeKey);
        }
    }

    private void Add(Guid userId, Guid entityId, string entityType, string type, string title, string body,
        string dedupeKey, bool emailQueued)
    {
        db.Notifications.Add(new PortalNotification
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            EntityId = entityId,
            EntityType = entityType,
            Type = type,
            Title = title,
            Body = body,
            DedupeKey = dedupeKey,
            EmailQueued = emailQueued,
            CreatedAt = clock.GetUtcNow(),
        });
    }

    public static void Configure(ModelBuilder model) => model.Entity<PortalNotification>(entity =>
    {
        entity.ToTable("notifications");
        entity.Property(row => row.Type).HasMaxLength(40);
        entity.Property(row => row.Title).HasMaxLength(120);
        entity.Property(row => row.Body).HasMaxLength(500);
        entity.Property(row => row.EntityType).HasMaxLength(30);
        entity.Property(row => row.DedupeKey).HasMaxLength(100);
        entity.HasIndex(row => new { row.UserId, row.DedupeKey }).IsUnique();
        entity.HasIndex(row => new { row.UserId, row.IsRead, row.CreatedAt });
    });
}

internal static class NotificationReads
{
    public static void MapCustomerNotifications(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/notifications").RequireAuthorization().WithTags("Notifications");
        group.MapGet("", async (HttpContext http, int? page, int? pageSize, PortalDbContext db) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var user = SessionIdentity.From(http.User)!.UserId;
            var size = Math.Clamp(pageSize ?? 25, 1, 100);
            var offset = (Math.Clamp(page ?? 1, 1, 1000) - 1) * size;
            return await db.Notifications.AsNoTracking().Where(row => row.UserId == user)
                .OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Id).Skip(offset).Take(size)
                .Select(row => new NotificationView(row.Id, row.Type, row.Title, row.Body, row.EntityType, row.EntityId,
                    row.IsRead, row.CreatedAt)).ToArrayAsync(http.RequestAborted);
        }).WithName("ListNotifications").Produces<NotificationView[]>();
        group.MapGet("/unread-count", async (HttpContext http, PortalDbContext db) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var user = SessionIdentity.From(http.User)!.UserId;
            var count = await db.Notifications.CountAsync(row => row.UserId == user && !row.IsRead, http.RequestAborted);
            return new UnreadNotificationCount(count);
        }).WithName("UnreadNotifications");

        var writes = group.MapGroup("").AddEndpointFilter<IdentityMutationFilter>();
        writes.MapPost("/{id:guid}/read", async Task<IResult> (HttpContext http, Guid id, PortalDbContext db) =>
        {
            var user = SessionIdentity.From(http.User)!.UserId;
            var row = await db.Notifications.SingleOrDefaultAsync(row => row.UserId == user && row.Id == id, http.RequestAborted);
            if (row is null)
            {
                return Results.NotFound();
            }
            row.IsRead = true;
            return Results.NoContent();
        }).WithName("ReadNotification").Produces(204).ProducesProblem(404);
        writes.MapPost("/read-all", async (HttpContext http, PortalDbContext db) =>
        {
            var user = SessionIdentity.From(http.User)!.UserId;
            await db.Notifications.Where(row => row.UserId == user && !row.IsRead)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.IsRead, true), http.RequestAborted);
            return Results.NoContent();
        }).WithName("ReadAllNotifications").Produces(204);
    }
}

internal sealed record UnreadNotificationCount(int Count);

internal sealed record NotificationView(Guid Id, string Type, string Title, string Body, string EntityType,
    Guid EntityId, bool IsRead, DateTimeOffset CreatedAt);
