using Banking.Api.Modules.Identity;

namespace Banking.Api.Modules.Documents;

internal static class DocumentEndpoints
{
    public static void MapKyc(this WebApplication app, RouteGroupBuilder applications)
    {
        app.MapGet("/api/v1/kyc/samples", (DemoKycSamples samples) => samples.Visible())
            .RequireAuthorization(policy => policy.RequireRole(PortalRoles.Customer)).WithName("ListKycSamples").WithTags("KYC");
        var group = applications.MapGroup("/{id:guid}/documents").WithTags("KYC");
        group.MapGet("", (HttpContext http, Guid id, DocumentWorkflows flow) => flow.List(http, id))
            .WithName("ListApplicationDocuments").Produces<DocumentView[]>();
        var writes = group.MapGroup("").AddEndpointFilter<IdentityMutationFilter>().RequireRateLimiting("document-upload");
        writes.MapPost("", (HttpContext http, Guid id, InitiateUpload input, DocumentWorkflows flow) => flow.Initiate(http, id, input))
            .WithName("InitiateDocumentUpload").Produces<DocumentUpload>(201).ProducesProblem(409);
        writes.MapPost("/{docId:guid}/complete", (HttpContext http, Guid id, Guid docId, CompleteUpload input, DocumentWorkflows flow) =>
            flow.Complete(http, id, docId, input)).WithName("CompleteDocumentUpload").Produces<DocumentView>(202).ProducesProblem(409);
        writes.MapDelete("/{docId:guid}", (HttpContext http, Guid id, Guid docId, Guid commandId, DocumentWorkflows flow) =>
            flow.Remove(http, id, docId, commandId)).WithName("RemoveApplicationDocument").Produces(204).ProducesProblem(409);
    }
}
