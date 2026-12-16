using Banking.Api.Modules.Identity;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static Banking.Api.Modules.Tickets.TicketRules;

namespace Banking.Api.Modules.Tickets;

internal interface ITicketReassignment
{
    Task Requeue(HttpContext http, Guid agentId);
}

internal sealed class TicketMaintenance(PortalDbContext db, TicketRecords records, TicketWorkflows workflows,
    TicketEscalations escalations, IStaffDirectory staff, TimeProvider clock) : ITicketReassignment
{
    public async Task Requeue(HttpContext http, Guid agentId)
    {
        var actor = SessionIdentity.From(http.User)!;
        var assigned = await db.Tickets.Where(row => row.AssignedAgentId == agentId && row.Status != Closed)
            .OrderBy(row => row.Id).ToArrayAsync(http.RequestAborted);
        foreach (var ticket in assigned)
        {
            var previous = ticket.Status;
            TicketWorkflows.Unassign(ticket);
            records.Touch(ticket, clock.GetUtcNow());
            await records.Record(ticket, "TICKET_REQUEUED", previous, http, actor);
        }
    }

    public async Task Check(Guid id, bool autoClose, CancellationToken cancellation)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(91824001)", cancellation);
        var ticket = await db.Tickets.SingleOrDefaultAsync(row => row.Id == id, cancellation);
        if (ticket is null)
        {
            return;
        }
        var now = clock.GetUtcNow();
        var cycle = await records.Cycle(ticket, cancellation);
        var active = ActiveStates.Contains(ticket.Status);
        var previous = ticket.Status;
        if (active)
        {
            RecordBreaches(cycle, now);
        }
        if (active && ticket.Category == Complaint && ticket.EscalationLevel == 0 &&
            (cycle.FirstBreachedAt.HasValue || cycle.ResolutionBreachedAt.HasValue))
        {
            ticket.EscalationLevel = 1;
            if (ticket.AssignedAgentId is not { } agent || !await staff.IsLead(agent, cancellation))
            {
                TicketWorkflows.Unassign(ticket);
            }
            var escalation = escalations.Add(ticket, TicketEscalations.Senior, "CUSTOMER_COMPLAINT", null, now);
            await workflows.LeadNotice(ticket, "TICKET_SENIOR_ROUTED", "Complaint breached its SLA", $"ticket-escalation:{escalation.Id:N}", cancellation);
            records.Touch(ticket, now);
            await records.Record(ticket, "COMPLAINT_SLA_ESCALATED", previous);
        }
        if (autoClose && ticket.Status == Resolved && ticket.ResolvedAt <= now.AddDays(-3))
        {
            TicketWorkflows.Finish(ticket, cycle, Closed, now);
            records.Touch(ticket, now);
            await records.Record(ticket, "TICKET_AUTO_CLOSED", Resolved);
        }

        var firstBreach = cycle.FirstBreachedAt.HasValue && !cycle.FirstBreachSent;
        var resolutionBreach = cycle.ResolutionBreachedAt.HasValue && !cycle.ResolutionBreachSent;
        var firstRisk = active && cycle.FirstRespondedAt is null && cycle.FirstBreachedAt is null && !cycle.FirstRiskSent &&
            AtRisk(cycle.StartedAt, cycle.FirstResponseDueAt, now);
        var resolutionRisk = active && cycle.PausedAt is null && cycle.ResolutionBreachedAt is null && !cycle.ResolutionRiskSent &&
            AtRisk(cycle.StartedAt + cycle.PausedDuration, cycle.ResolutionDueAt, now);
        if (firstBreach || resolutionBreach || firstRisk || resolutionRisk)
        {
            var recipients = ticket.AssignedAgentId is { } assigned ? [assigned] :
                await staff.Active(PortalRoles.Agent, ticket.EscalationLevel == 1, cancellation);
            foreach (var recipient in recipients)
            {
                if (firstBreach) Send(ticket, cycle, recipient, "first-breach", "First response SLA breached", true);
                if (resolutionBreach) Send(ticket, cycle, recipient, "resolution-breach", "Resolution SLA breached", true);
                if (firstRisk) Send(ticket, cycle, recipient, "first-risk", "First response SLA at risk", false);
                if (resolutionRisk) Send(ticket, cycle, recipient, "resolution-risk", "Resolution SLA at risk", false);
            }
            cycle.FirstBreachSent |= firstBreach;
            cycle.ResolutionBreachSent |= resolutionBreach;
            cycle.FirstRiskSent |= firstRisk;
            cycle.ResolutionRiskSent |= resolutionRisk;
            await records.Record(ticket, firstBreach || resolutionBreach ? "TICKET_SLA_BREACHED" : "TICKET_SLA_AT_RISK",
                ticket.Status, history: false);
        }
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
    }

    private void Send(SupportTicket ticket, TicketSlaCycle cycle, Guid recipient, string kind, string title, bool breach) =>
        records.Notice(ticket, recipient, breach ? "TICKET_SLA_BREACHED" : "TICKET_SLA_AT_RISK", title,
            "Open the support queue to check this ticket.", $"ticket-sla:{ticket.Id:N}:{cycle.CycleNo}:{kind}");
}

internal sealed class TicketWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<TicketWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        var nextAutoClose = clock.GetUtcNow();
        do
        {
            try
            {
                var now = clock.GetUtcNow();
                var autoClose = now >= nextAutoClose;
                await using var discovery = scopes.CreateAsyncScope();
                var db = discovery.ServiceProvider.GetRequiredService<PortalDbContext>();
                var candidates = await (from ticket in db.Tickets
                                        join cycle in db.TicketSlaCycles
                                            on new { ticket.Id, Cycle = ticket.ReopenedCount + 1 } equals new { Id = cycle.TicketId, Cycle = cycle.CycleNo }
                                        where ActiveStates.Contains(ticket.Status) ||
                                            (autoClose && ticket.Status == Resolved && ticket.ResolvedAt <= now.AddDays(-3)) ||
                                            (cycle.FirstBreachedAt != null && !cycle.FirstBreachSent) ||
                                            (cycle.ResolutionBreachedAt != null && !cycle.ResolutionBreachSent)
                                        orderby ticket.Id
                                        select ticket.Id).ToArrayAsync(stoppingToken);
                foreach (var id in candidates)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<TicketMaintenance>().Check(id, autoClose, stoppingToken);
                }
                if (autoClose)
                {
                    nextAutoClose = now.AddHours(1);
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Support background work failed with {ErrorType}", exception.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
