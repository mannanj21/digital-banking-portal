using Banking.Api.Modules.Identity;

namespace Banking.Api.Modules.Tickets;

internal static class TicketEndpoints
{
    public static void MapTickets(this WebApplication app)
    {
        var customer = app.MapGroup("/api/v1/tickets").WithTags("Customer tickets")
            .RequireAuthorization(policy => policy.RequireRole(PortalRoles.Customer));
        customer.MapGet("", (HttpContext http, int? page, TicketReads reads) => reads.List(http, false, page, null))
            .WithName("ListCustomerTickets").Produces<CustomerTicketRow[]>();
        customer.MapGet("/{id:guid}", (HttpContext http, Guid id, int? messagePage, TicketReads reads) => reads.Detail(http, id, false, messagePage))
            .WithName("GetCustomerTicket").Produces<TicketPublicDetail>();
        var customerWrites = customer.MapGroup("").AddEndpointFilter<IdentityMutationFilter>();
        customerWrites.MapPost("", (HttpContext http, NewTicket input, TicketWorkflows flow) => flow.Create(http, input))
            .WithName("CreateSupportTicket").Produces<TicketMutation>(201);
        customerWrites.MapPost("/{id:guid}/messages", (HttpContext http, Guid id, TicketMessageInput input, TicketWorkflows flow) =>
            flow.Message(http, id, input, false)).WithName("PostCustomerTicketMessage").Produces<TicketMutation>();
        customerWrites.MapPost("/{id:guid}/close", (HttpContext http, Guid id, TicketCommand input, TicketWorkflows flow) =>
            flow.Change(http, id, new(input.CommandId, input.RowVersion, "close", input.Confirmed), false))
            .WithName("CloseCustomerTicket").Produces<TicketMutation>();
        customerWrites.MapPost("/{id:guid}/reopen", (HttpContext http, Guid id, TicketCommand input, TicketWorkflows flow) =>
            flow.Change(http, id, new(input.CommandId, input.RowVersion, "reopen"), false))
            .WithName("ReopenCustomerTicket").Produces<TicketMutation>();

        var agent = app.MapGroup("/api/v1/agent/tickets").WithTags("Agent tickets")
            .RequireAuthorization(policy => policy.RequireRole(PortalRoles.Agent));
        agent.MapGet("", (HttpContext http, int? page, string? status, string? sort, bool? descending, TicketReads reads) => reads.List(http, true, page, status, sort, descending == true))
            .WithName("ListAgentTickets").Produces<AgentTicketRow[]>();
        var assigned = agent.MapGroup("").AddEndpointFilter<IdentityMutationFilter>();
        assigned.MapGet("/{id:guid}", (HttpContext http, Guid id, int? messagePage, TicketReads reads) => reads.Detail(http, id, true, messagePage))
            .WithName("GetAgentTicket").Produces<TicketAgentDetail>();
        assigned.MapGet("/{id:guid}/applications", (HttpContext http, Guid id, int? page, TicketReads reads) =>
            reads.EligibleApplications(http, id, page)).WithName("ListTicketApplicationChoices").Produces<Applications.SupportApplication[]>();
        assigned.MapGet("/{id:guid}/escalations", (HttpContext http, Guid id, TicketEscalations flow) => flow.AgentList(http, id))
            .WithName("ListAgentTicketEscalations").Produces<TicketEscalationView[]>();
        agent.MapGet("/options", () => new { TicketRules.Categories, TicketRules.Priorities, TicketRules.Reasons })
            .WithName("AgentTicketOptions");
        customer.MapGet("/options", () => new { TicketRules.Categories }).WithName("CustomerTicketOptions");

        assigned.MapPost("/{id:guid}/claim", (HttpContext http, Guid id, TicketCommand input, TicketWorkflows flow) =>
            flow.Claim(http, id, input)).WithName("ClaimSupportTicket").Produces<TicketMutation>();
        assigned.MapPost("/{id:guid}/release", (HttpContext http, Guid id, TicketCommand input, TicketWorkflows flow) =>
            flow.Release(http, id, input)).WithName("ReleaseSupportTicket").Produces<TicketMutation>();
        assigned.MapPost("/{id:guid}/messages", (HttpContext http, Guid id, TicketMessageInput input, TicketWorkflows flow) =>
            flow.Message(http, id, input, true)).WithName("PostAgentTicketMessage").Produces<TicketMutation>();
        assigned.MapPost("/{id:guid}/notes", (HttpContext http, Guid id, TicketMessageInput input, TicketWorkflows flow) =>
            flow.Message(http, id, input, true, true)).WithName("AddInternalTicketNote").Produces<TicketMutation>();
        assigned.MapPatch("/{id:guid}", (HttpContext http, Guid id, TicketChange input, TicketWorkflows flow) =>
            flow.Change(http, id, input, true)).WithName("ChangeAgentTicket").Produces<TicketMutation>();
        assigned.MapPost("/{id:guid}/escalations", (HttpContext http, Guid id, TicketEscalationInput input, TicketEscalations flow) =>
            flow.Raise(http, id, input)).WithName("RaiseTicketEscalation").Produces<TicketMutation>();
        assigned.MapPost("/{id:guid}/escalations/{escalationId:guid}/resolve",
            (HttpContext http, Guid id, Guid escalationId, TicketCommand input, TicketEscalations flow) =>
                flow.ResolveFlag(http, id, escalationId, input)).WithName("ResolveSupportEscalation").Produces<TicketMutation>();

        var review = app.MapGroup("/api/v1/review/escalations").WithTags("Reviewer")
            .RequireAuthorization(policy => policy.RequireRole(PortalRoles.Reviewer)).AddEndpointFilter<IdentityMutationFilter>();
        review.MapGet("", (HttpContext http, int? page, TicketEscalations flow) => flow.ReviewList(http, page))
            .WithName("ListReviewerEscalations").Produces<ReviewerEscalation[]>();
        review.MapPost("/{id:guid}/resolve", (HttpContext http, Guid id, ResolveReviewEscalation input, TicketEscalations flow) =>
            flow.ReviewResolve(http, id, input)).WithName("ResolveReviewerEscalation").Produces(204);
    }
}
