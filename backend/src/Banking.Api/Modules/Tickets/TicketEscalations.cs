using Banking.Api.Foundation;
using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Notifications;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static Banking.Api.Foundation.WorkflowCommands;
using static Banking.Api.Modules.Tickets.TicketRules;

namespace Banking.Api.Modules.Tickets;

internal sealed record TicketEscalationInput(Guid CommandId, long RowVersion, string Kind, string ReasonCode, bool Confirmed);
internal sealed record ReviewerEscalation(Guid Id, Guid ApplicationId, string ApplicationReference, string TicketReference, string ReasonCode,
    DateTimeOffset CreatedAt, bool CanResolve);

internal sealed class TicketEscalations(PortalDbContext db, ISupportApplications applications, IStaffDirectory staff,
    TicketWorkflows workflows, TicketReads reads, TicketRecords records, IApplicationNotifications notices, WorkflowCommands commands, TimeProvider clock)
{
    public const string Senior = "SENIOR";
    public const string Reviewer = "REVIEWER";
    public const string Compliance = "COMPLIANCE";

    public async Task<IResult> AgentList(HttpContext http, Guid id)
    {
        var actor = SessionIdentity.From(http.User)!.UserId;
        var cancellation = http.RequestAborted;
        http.Response.Headers.CacheControl = "no-store";
        return await reads.Assigned(actor, await staff.IsLead(actor, cancellation)).AnyAsync(row => row.Id == id, cancellation)
            ? Results.Ok(await reads.Escalations(id, cancellation)) : Results.NotFound();
    }

    public Task<IResult> Raise(HttpContext http, Guid id, TicketEscalationInput input) => workflows.Mutate(http, id, true, input.CommandId,
        input.RowVersion, "TICKET_ESCALATION_RAISED", input, async (ticket, _, actor, now) =>
        {
            var cancellation = http.RequestAborted;
            if (!input.Confirmed || !Reasons.Contains(input.ReasonCode) || input.Kind is not (Senior or Reviewer or Compliance))
            {
                return Error(400, "TICKET_ESCALATION_INVALID");
            }
            if (!ActiveStates.Contains(ticket.Status) || (input.Kind == Senior && ticket.EscalationLevel == 1))
            {
                return TicketWorkflows.InvalidState();
            }

            ReviewApplicationAssignment? assignment = null;
            if (input.Kind == Reviewer)
            {
                if (ticket.ApplicationId is not { } appId ||
                    await applications.Assignment(appId, cancellation) is not { Status: ApplicationStatus.Submitted or ApplicationStatus.UnderReview } eligible)
                {
                    return Error(409, "REVIEW_ESCALATION_UNAVAILABLE");
                }
                assignment = eligible;
            }
            var duplicate = await db.TicketEscalations.AnyAsync(row => row.Kind == input.Kind && row.ReasonCode == input.ReasonCode &&
                row.ResolvedAt == null && (input.Kind == Reviewer ? row.ApplicationId == ticket.ApplicationId : row.TicketId == id), cancellation);
            if (duplicate)
            {
                return Error(409, "TICKET_ESCALATION_EXISTS");
            }

            var escalation = Add(ticket, input.Kind, input.ReasonCode, actor.UserId, now);
            if (assignment is not null)
            {
                var app = await applications.Find(ticket.CustomerId, ticket.ApplicationId!.Value, cancellation);
                foreach (var reviewer in assignment.ReviewerId is { } reviewerId ? [reviewerId] :
                    await staff.Active(PortalRoles.Reviewer, false, cancellation))
                {
                    notices.Queue(reviewer, ticket.ApplicationId.Value, app!.ReferenceNo, "APPLICATION_ESCALATED",
                        "Application escalated by support", "Open reviewer escalations to review the request.", $"review-escalation:{escalation.Id:N}");
                }
            }
            else
            {
                ticket.EscalationLevel = 1;
                if (input.Kind == Senior || !await staff.IsLead(actor.UserId, cancellation))
                {
                    TicketWorkflows.Unassign(ticket);
                }
                await workflows.LeadNotice(ticket, input.Kind == Compliance ? "TICKET_COMPLIANCE_FLAGGED" : "TICKET_SENIOR_ROUTED",
                    input.Kind == Compliance ? "Compliance flag raised" : "Ticket escalated to senior support",
                    $"ticket-escalation:{escalation.Id:N}", cancellation);
            }
            return null;
        });

    public Task<IResult> ResolveFlag(HttpContext http, Guid ticketId, Guid id, TicketCommand input) =>
        workflows.Mutate(http, ticketId, true, input.CommandId, input.RowVersion, "TICKET_ESCALATION_RESOLVED", new { id, input },
            async (ticket, _, actor, now) =>
            {
                var cancellation = http.RequestAborted;
                if (!await staff.IsLead(actor.UserId, cancellation))
                {
                    return Results.NotFound();
                }
                if (!input.Confirmed || ticket.Status == Closed)
                {
                    return !input.Confirmed ? Error(400, "CONFIRMATION_REQUIRED") : TicketWorkflows.InvalidState();
                }
                var row = await db.TicketEscalations.SingleOrDefaultAsync(item => item.Id == id && item.TicketId == ticketId &&
                    (item.Kind == Compliance || item.Kind == Senior), cancellation);
                return Resolve(row, actor.UserId, now);
            });

    public async Task<IResult> ReviewList(HttpContext http, int? page)
    {
        var reviewer = SessionIdentity.From(http.User)!.UserId;
        var cancellation = http.RequestAborted;
        http.Response.Headers.CacheControl = "no-store";
        var output = new List<ReviewerEscalation>();
        var offset = (Math.Clamp(page ?? 1, 1, 1000) - 1) * 25;
        var visible = applications.ReviewableIds(reviewer, includePool: true);
        var candidates = await db.TicketEscalations.AsNoTracking().Where(row => row.Kind == Reviewer && row.ResolvedAt == null &&
                row.ApplicationId.HasValue && visible.Contains(row.ApplicationId.Value))
            .OrderBy(row => row.CreatedAt).ThenBy(row => row.Id).Skip(offset).Take(25).ToArrayAsync(cancellation);
        foreach (var row in candidates)
        {
            var applicationId = row.ApplicationId!.Value;
            var ticket = await db.Tickets.Where(ticket => ticket.Id == row.TicketId)
                .Select(ticket => new { ticket.ReferenceNo, ticket.CustomerId }).SingleAsync(cancellation);
            var app = await applications.Find(ticket.CustomerId, applicationId, cancellation);
            var assignment = await applications.Assignment(applicationId, cancellation);
            output.Add(new(row.Id, applicationId, app!.ReferenceNo, ticket.ReferenceNo, row.ReasonCode, row.CreatedAt,
                assignment?.ReviewerId == reviewer));
        }
        return Results.Ok(output);
    }

    public async Task<IResult> ReviewResolve(HttpContext http, Guid id, ResolveReviewEscalation input)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        if (!input.Confirmed || input.CommandId == Guid.Empty)
        {
            return Error(400, "TICKET_ESCALATION_INVALID");
        }
        var assigned = applications.ReviewableIds(actor.UserId, includePool: false);
        var row = await db.TicketEscalations.SingleOrDefaultAsync(item => item.Id == id && item.Kind == Reviewer &&
            item.ApplicationId.HasValue && assigned.Contains(item.ApplicationId.Value), cancellation);
        if (row is null)
        {
            return Results.NotFound();
        }
        var fingerprint = Fingerprint("REVIEW_ESCALATION_RESOLVED", new { id, input });
        if (await commands.Find(actor.UserId, input.CommandId, cancellation) is { } receipt)
        {
            return receipt.Fingerprint == fingerprint ? Results.NoContent() : Error(409, "COMMAND_REUSED");
        }
        if (Resolve(row, actor.UserId, clock.GetUtcNow()) is { } error)
        {
            return error;
        }
        var ticket = await db.Tickets.SingleAsync(item => item.Id == row.TicketId, cancellation);
        if (ticket.Status != Closed)
        {
            records.Touch(ticket, clock.GetUtcNow());
        }
        await records.Record(ticket, "REVIEW_ESCALATION_RESOLVED", ticket.Status, http, actor, history: false);
        commands.Record(actor.UserId, input.CommandId, fingerprint, id);
        return Results.NoContent();
    }

    public TicketEscalation Add(SupportTicket ticket, string kind, string reasonCode, Guid? actor, DateTimeOffset now)
    {
        var row = new TicketEscalation
        {
            Id = Guid.NewGuid(),
            TicketId = ticket.Id,
            ApplicationId = kind == Reviewer ? ticket.ApplicationId : null,
            Kind = kind,
            ReasonCode = reasonCode,
            RaisedBy = actor,
            CreatedAt = now,
        };
        db.TicketEscalations.Add(row);
        return row;
    }

    private static IResult? Resolve(TicketEscalation? row, Guid actor, DateTimeOffset now)
    {
        if (row is null)
        {
            return Results.NotFound();
        }
        if (row.ResolvedAt.HasValue)
        {
            return Error(409, "TICKET_ESCALATION_RESOLVED");
        }
        row.ResolvedAt = now;
        row.ResolvedBy = actor;
        return null;
    }
}

internal sealed record ResolveReviewEscalation(Guid CommandId, bool Confirmed);
