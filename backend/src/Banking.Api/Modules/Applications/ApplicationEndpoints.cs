using Banking.Api.Modules.Identity;

namespace Banking.Api.Modules.Applications;

internal static class ApplicationEndpoints
{
    public static RouteGroupBuilder MapApplications(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/applications").WithTags("Applications")
            .RequireAuthorization(policy => policy.RequireRole(PortalRoles.Customer));
        group.MapGet("", (HttpContext http, int? page, int? pageSize, ApplicationWorkflows flow) => flow.List(http, page, pageSize))
            .WithName("ListApplications");
        group.MapGet("/{id:guid}", (HttpContext http, Guid id, ApplicationWorkflows flow) => flow.Get(http, id))
            .WithName("GetApplication").Produces<ApplicationDetail>().ProducesProblem(404);

        var writes = group.MapGroup("").AddEndpointFilter<IdentityMutationFilter>();
        writes.MapPost("", (HttpContext http, CreateDraft input, ApplicationWorkflows flow) => flow.Create(http, input))
            .WithName("CreateApplicationDraft").Produces<ApplicationDetail>(201).ProducesValidationProblem().ProducesProblem(409);
        writes.MapPut("/{id:guid}", (HttpContext http, Guid id, UpdateDraft input, ApplicationWorkflows flow) => flow.Update(http, id, input))
            .WithName("UpdateApplicationDraft").Produces<ApplicationDetail>().ProducesValidationProblem().ProducesProblem(409);
        writes.MapPost("/{id:guid}/submit", (HttpContext http, Guid id, SubmitDraft input, ApplicationWorkflows flow) => flow.Submit(http, id, input))
            .WithName("SubmitApplication").Produces<ApplicationDetail>().ProducesValidationProblem().ProducesProblem(409);
        writes.MapPost("/{id:guid}/resubmit", (HttpContext http, Guid id, ResubmitApplication input, ApplicationWorkflows flow) => flow.Resubmit(http, id, input))
            .WithName("ResubmitApplication").Produces<ApplicationDetail>().ProducesValidationProblem().ProducesProblem(409);
        writes.MapPost("/{id:guid}/withdraw", (HttpContext http, Guid id, WithdrawApplication input, ApplicationWorkflows flow) => flow.Withdraw(http, id, input))
            .WithName("WithdrawApplication").Produces<ApplicationDetail>().ProducesProblem(409);
        return group;
    }
}
