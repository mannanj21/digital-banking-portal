using Banking.Api.Foundation;
using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Profiles;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static Banking.Api.Foundation.WorkflowCommands;
using static Banking.Api.Modules.Tickets.TicketRules;

namespace Banking.Api.Modules.Tickets;

internal sealed record NewTicket(Guid CommandId, string Subject, string Category, string Message, Guid? ApplicationId);
internal sealed record TicketCommand(Guid CommandId, long RowVersion, bool Confirmed = false);
internal sealed record TicketMessageInput(Guid CommandId, long RowVersion, string Body, bool RequestInformation = false);
internal sealed record TicketChange(Guid CommandId, long RowVersion, string Operation, bool Confirmed = false,
    string? Priority = null, Guid? ApplicationId = null);
internal sealed record TicketMutation(Guid Id, string ReferenceNo, string Status, long RowVersion);

internal sealed class TicketWorkflows(PortalDbContext db, TicketReads reads, TicketRecords records, ISupportApplications applications,
    IStaffDirectory staff, WorkflowCommands commands, TimeProvider clock)
{
    public async Task<IResult> Create(HttpContext http, NewTicket input)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        if (input.CommandId == Guid.Empty || CleanText(input.Subject, 3, 140) is not { } subject ||
            subject.Any(char.IsControl) || CleanText(input.Message, 3, 4000) is not { } body || !Categories.Contains(input.Category))
        {
            return Error(400, "TICKET_INPUT_INVALID");
        }
        var fingerprint = Fingerprint("TICKET_CREATE", input);
        if (await commands.Find(actor.UserId, input.CommandId, cancellation) is { } saved)
        {
            if (saved.Fingerprint != fingerprint)
            {
                return Error(409, "COMMAND_REUSED");
            }
            return await reads.Owned(actor.UserId).SingleOrDefaultAsync(row => row.Id == saved.ResultId, cancellation) is { } prior
                ? Created(prior) : Results.NotFound();
        }
        if (await AtLimit(actor.UserId, cancellation))
        {
            return Error(409, "TICKET_ACTIVE_LIMIT");
        }
        var application = input.ApplicationId is { } appId ? await applications.Find(actor.UserId, appId, cancellation) : null;
        if (input.ApplicationId.HasValue && application is null)
        {
            return Results.NotFound();
        }

        var now = clock.GetUtcNow();
        var number = await db.Database.SqlQueryRaw<long>("SELECT nextval('ticket_reference_number') AS \"Value\"").SingleAsync(cancellation);
        var ticket = new SupportTicket
        {
            Id = Guid.NewGuid(),
            CustomerId = actor.UserId,
            ApplicationId = application?.Id,
            Subject = subject,
            Category = input.Category,
            Priority = await SuggestedPriority(input.Category, actor.UserId, application, null, now, cancellation),
            EscalationLevel = input.Category == Fraud ? 1 : 0,
            ReferenceNo = $"TKT-{ProfileRules.IndiaDate(now).Year}-{number:D6}",
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Tickets.Add(ticket);
        db.TicketSlaCycles.Add(Start(ticket, now));
        AddMessage(ticket, actor, body, false, now);
        commands.Record(actor.UserId, input.CommandId, fingerprint, ticket.Id);
        records.Notice(ticket, actor.UserId, "TICKET_CREATED", input.Category == Complaint ? "Complaint received" : "Ticket created",
            "The support team received your message.", $"ticket-created:{ticket.Id:N}");
        if (ticket.EscalationLevel == 1)
        {
            await LeadNotice(ticket, "TICKET_SENIOR_ROUTED", "New fraud or security ticket", $"ticket-fraud:{ticket.Id:N}", cancellation);
        }
        await records.Record(ticket, "TICKET_CREATED", null, http, actor);
        return Created(ticket);
    }

    public Task<IResult> Claim(HttpContext http, Guid id, TicketCommand input) => Mutate(http, id, true, input.CommandId, input.RowVersion,
        "TICKET_CLAIMED", input, (ticket, _, actor, _) =>
        {
            if (ticket.AssignedAgentId is not null || !ActiveStates.Contains(ticket.Status))
            {
                return Task.FromResult<IResult?>(InvalidState());
            }
            ticket.AssignedAgentId = actor.UserId;
            if (ticket.Status == Open)
            {
                ticket.Status = InProgress;
            }
            records.Notice(ticket, actor.UserId, "TICKET_ASSIGNED", "Ticket assigned", "Open the queue to review your assigned ticket.",
                $"ticket-claim:{id:N}:{input.CommandId:N}");
            return Task.FromResult<IResult?>(null);
        }, allowQueue: true);

    public Task<IResult> Release(HttpContext http, Guid id, TicketCommand input) => Mutate(http, id, true, input.CommandId, input.RowVersion,
        "TICKET_RELEASED", input, (ticket, _, _, _) =>
        {
            if (!ActiveStates.Contains(ticket.Status))
            {
                return Task.FromResult<IResult?>(InvalidState());
            }
            Unassign(ticket);
            return Task.FromResult<IResult?>(null);
        });

    public Task<IResult> Message(HttpContext http, Guid id, TicketMessageInput input, bool agent, bool note = false)
    {
        var action = note ? "TICKET_NOTE_ADDED" : "TICKET_MESSAGE_ADDED";
        return Mutate(http, id, agent, input.CommandId, input.RowVersion, action, input, async (ticket, cycle, actor, now) =>
        {
            if (ticket.Status == Closed || !note && !ActiveStates.Contains(ticket.Status))
            {
                return InvalidState();
            }
            if (CleanText(input.Body, 1, 4000) is not { } body || input.RequestInformation && (!agent || note))
            {
                return Error(400, "TICKET_MESSAGE_INVALID");
            }
            AddMessage(ticket, actor, body, note, now);
            if (note)
            {
                return null;
            }

            if (agent)
            {
                cycle.FirstRespondedAt ??= now;
                if (input.RequestInformation && ticket.Status != Waiting)
                {
                    ticket.Status = Waiting;
                    cycle.PausedAt = now;
                }
                await records.CustomerNotice(ticket, "TICKET_AGENT_REPLIED", "Support team replied",
                    "Open your ticket to read the reply.", $"ticket-message:{id:N}:{input.CommandId:N}", true, http.RequestAborted);
            }
            else
            {
                if (ticket.Status == Waiting)
                {
                    Resume(cycle, now);
                    ticket.Status = InProgress;
                }
                if (ticket.AssignedAgentId is { } agentId)
                {
                    records.Notice(ticket, agentId, "TICKET_CUSTOMER_REPLIED", "Customer replied", "Open the ticket to read the reply.",
                        $"ticket-message:{id:N}:{input.CommandId:N}");
                }
            }
            return null;
        });
    }

    public Task<IResult> Change(HttpContext http, Guid id, TicketChange input, bool agent)
    {
        var action = input.Operation switch
        {
            "close" => "TICKET_CLOSED",
            "reopen" => "TICKET_REOPENED",
            "resolve" when agent => "TICKET_RESOLVED",
            "priority" when agent => "TICKET_PRIORITY_CHANGED",
            "link" when agent => "TICKET_APPLICATION_LINKED",
            _ => null,
        };
        return action is null ? Task.FromResult(Error(400, "TICKET_CHANGE_INVALID")) :
            Mutate(http, id, agent, input.CommandId, input.RowVersion, action, input, async (ticket, cycle, _, now) =>
        {
            var cancellation = http.RequestAborted;
            switch (input.Operation)
            {
                case "close":
                    if (!input.Confirmed || ticket.Status == Closed)
                    {
                        return !input.Confirmed ? Error(400, "CONFIRMATION_REQUIRED") : InvalidState();
                    }
                    Finish(ticket, cycle, Closed, now);
                    return null;
                case "reopen":
                    if (ticket.Status != Resolved)
                    {
                        return InvalidState();
                    }
                    if (await AtLimit(ticket.CustomerId, cancellation))
                    {
                        return Error(409, "TICKET_ACTIVE_LIMIT");
                    }
                    ticket.Status = InProgress;
                    ticket.ReopenedCount++;
                    ticket.ResolvedAt = null;
                    db.TicketSlaCycles.Add(Start(ticket, now));
                    if (!agent && ticket.AssignedAgentId is { } agentId)
                    {
                        records.Notice(ticket, agentId, "TICKET_REOPENED", "Customer reopened a ticket", "Open the ticket to continue handling it.",
                            $"ticket-reopened:{id:N}:{ticket.ReopenedCount}");
                    }
                    return null;
                case "resolve":
                    if (!ActiveStates.Contains(ticket.Status))
                    {
                        return InvalidState();
                    }
                    if (ticket.Category == Complaint && cycle.FirstRespondedAt is null)
                    {
                        return Error(409, "COMPLAINT_REPLY_REQUIRED");
                    }
                    Finish(ticket, cycle, Resolved, now);
                    await records.CustomerNotice(ticket, "TICKET_RESOLVED", "Ticket resolved", "Open your ticket to review the outcome.",
                        $"ticket-resolved:{id:N}:{input.CommandId:N}", true, cancellation);
                    return null;
                case "priority":
                    var priority = Array.IndexOf(Priorities, input.Priority);
                    if (!ActiveStates.Contains(ticket.Status))
                    {
                        return InvalidState();
                    }
                    if (priority < 0 || (ticket.Category == Fraud && priority != 3))
                    {
                        return Error(400, "TICKET_PRIORITY_INVALID");
                    }
                    ticket.Priority = priority;
                    Recalculate(cycle, priority);
                    return null;
                case "link":
                    if (!ActiveStates.Contains(ticket.Status) || ticket.ApplicationId.HasValue)
                    {
                        return InvalidState();
                    }
                    if (!input.Confirmed || input.ApplicationId is not { } applicationId)
                    {
                        return Error(400, "TICKET_LINK_CONFIRMATION_REQUIRED");
                    }
                    if (await applications.Find(ticket.CustomerId, applicationId, cancellation) is not { } application)
                    {
                        return Results.NotFound();
                    }
                    ticket.ApplicationId = applicationId;
                    ticket.Priority = Math.Max(ticket.Priority, await SuggestedPriority(ticket.Category, ticket.CustomerId,
                        application, ticket.Id, now, cancellation));
                    Recalculate(cycle, ticket.Priority);
                    return null;
                default:
                    return Error(400, "TICKET_CHANGE_INVALID");
            }
        });
    }

    public async Task<IResult> Mutate<T>(HttpContext http, Guid id, bool agent, Guid commandId, long rowVersion, string action, T input,
        Func<SupportTicket, TicketSlaCycle, SessionIdentity, DateTimeOffset, Task<IResult?>> apply, bool allowQueue = false)
    {
        if (commandId == Guid.Empty)
        {
            return Error(400, "COMMAND_ID_REQUIRED");
        }
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        var fingerprint = Fingerprint(action, new { id, input, agent });
        var receipt = await commands.Find(actor.UserId, commandId, cancellation);
        if (receipt is not null && receipt.Fingerprint != fingerprint)
        {
            return Error(409, "COMMAND_REUSED");
        }
        var lead = agent && await staff.IsLead(actor.UserId, cancellation);
        var candidates = agent ? db.Tickets.Where(row => (lead || row.EscalationLevel == 0) &&
            (row.AssignedAgentId == actor.UserId || (allowQueue || receipt != null) && row.AssignedAgentId == null &&
                ActiveStates.Contains(row.Status))) : reads.Owned(actor.UserId);
        var ticket = await candidates.SingleOrDefaultAsync(row => row.Id == id, cancellation);
        if (ticket is null)
        {
            return Results.NotFound();
        }
        if (receipt is not null)
        {
            return Results.Ok(View(ticket));
        }
        if (ticket.RowVersion != rowVersion)
        {
            return Error(409, "TICKET_CHANGED");
        }
        var now = clock.GetUtcNow();
        var previous = ticket.Status;
        var cycle = await records.Cycle(ticket, cancellation);
        var priorFirstBreach = cycle.FirstBreachedAt;
        var priorResolutionBreach = cycle.ResolutionBreachedAt;
        if (cycle.EndedAt is null)
        {
            RecordBreaches(cycle, now);
        }
        if (await apply(ticket, cycle, actor, now) is { } error)
        {
            cycle.FirstBreachedAt = priorFirstBreach;
            cycle.ResolutionBreachedAt = priorResolutionBreach;
            return error;
        }
        if (cycle.EndedAt is null)
        {
            RecordBreaches(cycle, now);
        }
        records.Touch(ticket, now);
        commands.Record(actor.UserId, commandId, fingerprint, id);
        await records.Record(ticket, action, previous, http, actor);
        return Results.Ok(View(ticket));
    }

    private async Task<int> SuggestedPriority(string category, Guid customer, SupportApplication? app, Guid? excluding, DateTimeOffset now,
        CancellationToken cancellation)
    {
        var overdue = app is { Status: ApplicationStatus.UnderReview or ApplicationStatus.InfoRequested, SubmittedAt: { } submitted }
            && submitted < now.AddDays(-5);
        var repeat = app is not null && await db.Tickets.AnyAsync(row => row.CustomerId == customer && row.ApplicationId == app.Id &&
            (excluding == null || row.Id != excluding) && row.CreatedAt >= now.AddDays(-14), cancellation);
        return InitialPriority(category, overdue, repeat);
    }

    private async Task<bool> AtLimit(Guid customer, CancellationToken cancellation) =>
        await db.Tickets.CountAsync(row => row.CustomerId == customer && ActiveStates.Contains(row.Status), cancellation) >= ActiveLimit;

    public async Task LeadNotice(SupportTicket ticket, string action, string title, string key, CancellationToken cancellation)
    {
        foreach (var lead in await staff.Active(PortalRoles.Agent, true, cancellation))
        {
            records.Notice(ticket, lead, action, title, "Open the support queue to review the ticket.", key);
        }
    }

    private void AddMessage(SupportTicket ticket, SessionIdentity actor, string body, bool note, DateTimeOffset now) =>
        db.TicketMessages.Add(new TicketMessage
        {
            Id = Guid.NewGuid(),
            TicketId = ticket.Id,
            SenderId = actor.UserId,
            SenderRole = actor.Role,
            Body = body,
            IsInternalNote = note,
            CreatedAt = now,
        });

    public static void Unassign(SupportTicket ticket)
    {
        ticket.AssignedAgentId = null;
        if (ticket.Status == InProgress)
        {
            ticket.Status = Open;
        }
    }

    public static void Finish(SupportTicket ticket, TicketSlaCycle cycle, string status, DateTimeOffset now)
    {
        if (cycle.EndedAt is null)
        {
            Resume(cycle, now);
            cycle.EndedAt = now;
        }
        ticket.Status = status;
        if (status == Closed)
        {
            ticket.ClosedAt = now;
        }
        else
        {
            ticket.ResolvedAt = now;
        }
    }

    private static TicketMutation View(SupportTicket ticket) => new(ticket.Id, ticket.ReferenceNo, ticket.Status, ticket.RowVersion);
    private static IResult Created(SupportTicket ticket) => Results.Created($"/api/v1/tickets/{ticket.Id}", View(ticket));
    internal static IResult InvalidState() => Error(409, "TICKET_STATE_INVALID");
}
