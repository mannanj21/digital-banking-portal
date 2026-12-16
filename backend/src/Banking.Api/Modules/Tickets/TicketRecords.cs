using Banking.Api.Modules.Audit;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Notifications;
using Banking.Api.Modules.Profiles;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Tickets;

internal sealed class TicketRecords(PortalDbContext db, ITicketNotifications notifications,
    IApplicationProfiles profiles, IAuditTrail audit, TimeProvider clock)
{
    public Task<TicketSlaCycle> Cycle(SupportTicket ticket, CancellationToken cancellation, bool tracking = true)
    {
        var source = tracking ? db.TicketSlaCycles : db.TicketSlaCycles.AsNoTracking();
        return source.SingleAsync(row => row.TicketId == ticket.Id && row.CycleNo == ticket.ReopenedCount + 1, cancellation);
    }

    public void Touch(SupportTicket ticket, DateTimeOffset now)
    {
        ticket.UpdatedAt = now;
        ticket.RowVersion++;
    }

    public void Notice(SupportTicket ticket, Guid recipient, string action, string title, string body, string key)
        => notifications.Ticket(recipient, ticket.Id, ticket.ReferenceNo, action, title, body, key);

    public async Task CustomerNotice(SupportTicket ticket, string action, string title, string body, string key,
        bool email, CancellationToken cancellation)
    {
        var profile = email ? await profiles.Get(ticket.CustomerId, cancellation) : null;
        notifications.Ticket(ticket.CustomerId, ticket.Id, ticket.ReferenceNo, action, title, body, key,
            profile is { EmailUpdatesEnabled: true } ? profile.Email : null);
    }

    public async Task Record(SupportTicket ticket, string action, string? previous, HttpContext? http = null,
        SessionIdentity? actor = null, bool history = true)
    {
        if (history)
        {
            db.TicketTransitions.Add(new TicketTransition
            {
                Id = Guid.NewGuid(),
                TicketId = ticket.Id,
                ActorId = actor?.UserId,
                Action = action,
                FromStatus = previous,
                ToStatus = ticket.Status,
                CreatedAt = clock.GetUtcNow(),
            });
        }
        await audit.AppendAsync(action, "TICKET", ticket.Id, actor?.UserId, actor?.Role ?? "System",
            http?.TraceIdentifier ?? Guid.NewGuid().ToString("N"), http?.Connection.RemoteIpAddress?.ToString());
    }
}
