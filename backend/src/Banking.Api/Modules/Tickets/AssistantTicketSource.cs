using Banking.Api.Modules.Identity;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Tickets;

internal sealed record AssistantMessage(string Role, string Text, DateTimeOffset At);
internal sealed record AssistantTicket(Guid Id, Guid CustomerId, Guid? ApplicationId, string Reference, string Subject,
    string Category, string Status, string Priority, int EscalationLevel, long Version, DateTimeOffset CreatedAt,
    TicketSlaView Sla, AssistantMessage[] Messages, int MessageCount, TicketEscalationView[] Escalations,
    Dictionary<string, int> RecentTicketCategories, AssistantMessage? OpeningMessage = null);

internal sealed class AssistantTicketSource(PortalDbContext db, TicketReads reads, TicketRecords records, IStaffDirectory staff, TimeProvider clock)
{
    public async Task<AssistantTicket?> Get(Guid actor, Guid id, CancellationToken cancellation)
    {
        var lead = await staff.IsLead(actor, cancellation);
        var ticket = await reads.Assigned(actor, lead).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellation);
        if (ticket is null)
        {
            return null;
        }
        var now = clock.GetUtcNow();
        var publicMessages = db.TicketMessages.Where(row => row.TicketId == id && !row.IsInternalNote);
        var count = await publicMessages.CountAsync(cancellation);
        var opening = await publicMessages.Where(row => row.SenderRole == PortalRoles.Customer)
            .OrderBy(row => row.CreatedAt).ThenBy(row => row.Id)
            .Select(row => new AssistantMessage(row.SenderRole, row.Body, row.CreatedAt)).FirstOrDefaultAsync(cancellation);
        var rows = await publicMessages.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(20)
            .Select(row => new AssistantMessage(row.SenderRole, row.Body, row.CreatedAt)).ToArrayAsync(cancellation);
        Array.Reverse(rows);
        var recent = await reads.Owned(ticket.CustomerId).Where(row => row.Id != id && row.CreatedAt >= now.AddDays(-90))
            .GroupBy(row => row.Category).Select(group => new { Category = group.Key, Count = group.Count() })
            .OrderBy(group => group.Category)
            .ToDictionaryAsync(row => row.Category, row => row.Count, cancellation);
        return new(ticket.Id, ticket.CustomerId, ticket.ApplicationId, ticket.ReferenceNo, ticket.Subject, ticket.Category,
            ticket.Status, TicketRules.Priorities[ticket.Priority], ticket.EscalationLevel, ticket.RowVersion, ticket.CreatedAt,
            TicketSlaView.From(await records.Cycle(ticket, cancellation, tracking: false), now), rows, count,
            await reads.Escalations(id, cancellation), recent, rows.Length > 0 && opening is not null && !rows.Contains(opening) ? opening : null);
    }

    public Task<string[]> OpenReviewerReasons(Guid application, CancellationToken cancellation) => db.TicketEscalations
        .Where(row => row.ApplicationId == application && row.Kind == TicketEscalations.Reviewer && row.ResolvedAt == null)
        .Select(row => row.ReasonCode).OrderBy(reason => reason).ToArrayAsync(cancellation);
}
