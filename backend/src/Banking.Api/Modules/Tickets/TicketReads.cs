using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Identity;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static Banking.Api.Foundation.WorkflowCommands;

namespace Banking.Api.Modules.Tickets;

internal sealed record CustomerTicketRow(Guid Id, string ReferenceNo, string Subject, string Category, string Status, DateTimeOffset UpdatedAt);
internal sealed record AgentTicketRow(Guid Id, string ReferenceNo, string Category, string Status, string Priority, int EscalationLevel,
    bool CanClaim, long RowVersion, DateTimeOffset CreatedAt, TicketSlaView Sla);
internal sealed record TicketSlaView(int Cycle, DateTimeOffset FirstResponseDueAt, DateTimeOffset ResolutionDueAt,
    DateTimeOffset? FirstRespondedAt, bool Paused, bool FirstBreached, bool ResolutionBreached, bool FirstAtRisk,
    bool ResolutionAtRisk, DateTimeOffset? EndedAt)
{
    public static TicketSlaView From(TicketSlaCycle cycle, DateTimeOffset now) => new(cycle.CycleNo, cycle.FirstResponseDueAt,
        cycle.ResolutionDueAt, cycle.FirstRespondedAt, cycle.PausedAt.HasValue, cycle.FirstBreachedAt.HasValue,
        cycle.ResolutionBreachedAt.HasValue, cycle.EndedAt is null && cycle.FirstRespondedAt is null && cycle.FirstBreachedAt is null &&
            TicketRules.AtRisk(cycle.StartedAt, cycle.FirstResponseDueAt, now),
        cycle.EndedAt is null && cycle.PausedAt is null && cycle.ResolutionBreachedAt is null &&
            TicketRules.AtRisk(cycle.StartedAt + cycle.PausedDuration, cycle.ResolutionDueAt, now), cycle.EndedAt);
}
internal sealed record TicketMessageView(Guid Id, string Sender, string Body, bool IsInternalNote, DateTimeOffset CreatedAt);
internal sealed record TicketPublicDetail(Guid Id, string ReferenceNo, string Subject, string Category, string Status, long RowVersion,
    SupportApplication? Application, TicketMessageView[] Messages);
internal sealed record TicketAgentDetail(TicketPublicDetail Ticket, string Priority, int EscalationLevel,
    TicketSlaView Sla, SupportApplicationDetails? LinkedApplication, TicketEscalationView[] Escalations, bool IsLead);
internal sealed record TicketEscalationView(Guid Id, string Kind, string ReasonCode, DateTimeOffset CreatedAt, DateTimeOffset? ResolvedAt);

internal sealed class TicketReads(PortalDbContext db, ISupportApplications applications, IStaffDirectory staff, TicketRecords records,
    TimeProvider clock)
{
    public IQueryable<SupportTicket> Owned(Guid actor) => db.Tickets.Where(row => row.CustomerId == actor);
    public IQueryable<SupportTicket> Assigned(Guid actor, bool lead) => db.Tickets
        .Where(row => row.AssignedAgentId == actor && (lead || row.EscalationLevel == 0));

    public async Task<IResult> List(HttpContext http, bool agent, int? page, string? status, string? sort = null, bool descending = false)
    {
        http.Response.Headers.CacheControl = "no-store";
        var actor = SessionIdentity.From(http.User)!.UserId;
        var cancellation = http.RequestAborted;
        var offset = (Math.Clamp(page ?? 1, 1, 1000) - 1) * 25;
        if (!agent)
        {
            return Results.Ok(await Owned(actor).OrderByDescending(row => row.UpdatedAt).ThenBy(row => row.Id).Skip(offset).Take(25)
                .Select(row => new CustomerTicketRow(row.Id, row.ReferenceNo, row.Subject, row.Category, row.Status, row.UpdatedAt))
                .ToArrayAsync(cancellation));
        }
        if (status is not null && !TicketRules.ActiveStates.Contains(status) && status != TicketRules.Resolved && status != TicketRules.Closed)
        {
            return Error(400, "TICKET_FILTER_INVALID");
        }

        var lead = await staff.IsLead(actor, cancellation);
        var visible = db.Tickets.Where(row => (lead || row.EscalationLevel == 0) &&
            (row.AssignedAgentId == actor || row.AssignedAgentId == null && TicketRules.ActiveStates.Contains(row.Status)));
        visible = status is null ? visible.Where(row => TicketRules.ActiveStates.Contains(row.Status)) : visible.Where(row => row.Status == status);
        var query = from ticket in visible.AsNoTracking()
                    join cycle in db.TicketSlaCycles.AsNoTracking()
                        on new { ticket.Id, Cycle = ticket.ReopenedCount + 1 } equals new { Id = cycle.TicketId, Cycle = cycle.CycleNo }
                    let deadline = cycle.FirstRespondedAt == null && (cycle.PausedAt != null || cycle.FirstResponseDueAt < cycle.ResolutionDueAt)
                        ? cycle.FirstResponseDueAt : cycle.PausedAt == null ? (DateTimeOffset?)cycle.ResolutionDueAt : null
                    select new
                    {
                        ticket.Id,
                        ticket.ReferenceNo,
                        ticket.Category,
                        ticket.Status,
                        ticket.Priority,
                        ticket.EscalationLevel,
                        CanClaim = ticket.AssignedAgentId == null,
                        ticket.RowVersion,
                        ticket.CreatedAt,
                        Deadline = deadline,
                        Cycle = cycle
                    };
        if (sort is not (null or "reference" or "status" or "priority" or "deadline"))
            return Error(400, "TICKET_FILTER_INVALID");
        var ordered = sort switch
        {
            "reference" => descending ? query.OrderByDescending(r => r.ReferenceNo) : query.OrderBy(r => r.ReferenceNo),
            "status" => descending ? query.OrderByDescending(r => r.Status) : query.OrderBy(r => r.Status),
            "priority" => descending ? query.OrderByDescending(r => r.Priority) : query.OrderBy(r => r.Priority),
            "deadline" => descending ? query.OrderBy(r => r.Deadline == null).ThenByDescending(r => r.Deadline)
                                     : query.OrderBy(r => r.Deadline == null).ThenBy(r => r.Deadline),
            _ => query.OrderByDescending(r => r.Priority).ThenBy(r => r.Deadline)
        };
        var rows = await ordered.ThenBy(r => r.CreatedAt).ThenBy(r => r.Id).Skip(offset).Take(25).ToArrayAsync(cancellation);
        var now = clock.GetUtcNow();
        return Results.Ok(rows.Select(row => new AgentTicketRow(row.Id, row.ReferenceNo, row.Category, row.Status,
            TicketRules.Priorities[row.Priority], row.EscalationLevel, row.CanClaim, row.RowVersion, row.CreatedAt,
            TicketSlaView.From(row.Cycle, now))).ToArray());
    }

    public async Task<IResult> Detail(HttpContext http, Guid id, bool agent, int? messagePage)
    {
        http.Response.Headers.CacheControl = "no-store";
        var actor = SessionIdentity.From(http.User)!.UserId;
        var cancellation = http.RequestAborted;
        var lead = agent && await staff.IsLead(actor, cancellation);
        var ticket = await (agent ? Assigned(actor, lead) : Owned(actor)).SingleOrDefaultAsync(row => row.Id == id, cancellation);
        if (ticket is null)
        {
            return Results.NotFound();
        }

        var messages = await db.TicketMessages.AsNoTracking().Where(row => row.TicketId == id && (agent || !row.IsInternalNote))
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Skip((Math.Clamp(messagePage ?? 1, 1, 1000) - 1) * 50)
            .Take(50).Select(row => new TicketMessageView(row.Id, row.SenderRole == PortalRoles.Customer
                ? "Customer" : "Support team", row.Body, row.IsInternalNote, row.CreatedAt)).ToArrayAsync(cancellation);
        Array.Reverse(messages);
        var linked = ticket.ApplicationId is { } appId && agent ? await applications.Details(ticket.CustomerId, appId, cancellation) : null;
        var application = agent ? linked?.Application : ticket.ApplicationId is { } owned
            ? await applications.Find(ticket.CustomerId, owned, cancellation) : null;
        var detail = new TicketPublicDetail(id, ticket.ReferenceNo, ticket.Subject, ticket.Category, ticket.Status, ticket.RowVersion,
            application, messages);
        return agent ? Results.Ok(new TicketAgentDetail(detail, TicketRules.Priorities[ticket.Priority], ticket.EscalationLevel,
            TicketSlaView.From(await records.Cycle(ticket, cancellation), clock.GetUtcNow()), linked, await Escalations(id, cancellation), lead)) : Results.Ok(detail);
    }

    public async Task<IResult> EligibleApplications(HttpContext http, Guid id, int? page)
    {
        http.Response.Headers.CacheControl = "no-store";
        var actor = SessionIdentity.From(http.User)!.UserId;
        var cancellation = http.RequestAborted;
        var customer = await Assigned(actor, await staff.IsLead(actor, cancellation))
            .Where(row => row.Id == id && row.ApplicationId == null && TicketRules.ActiveStates.Contains(row.Status))
            .Select(row => (Guid?)row.CustomerId).SingleOrDefaultAsync(cancellation);
        return customer.HasValue ? Results.Ok(await applications.List(customer.Value, page ?? 1, cancellation)) : Results.NotFound();
    }

    public Task<TicketEscalationView[]> Escalations(Guid id, CancellationToken cancellation) => db.TicketEscalations
        .Where(row => row.TicketId == id).OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Id)
        .Select(row => new TicketEscalationView(row.Id, row.Kind, row.ReasonCode, row.CreatedAt, row.ResolvedAt)).ToArrayAsync(cancellation);
}
