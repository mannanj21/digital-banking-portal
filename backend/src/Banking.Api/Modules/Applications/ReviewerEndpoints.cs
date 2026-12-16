using Banking.Api.Modules.Documents;
using Banking.Api.Modules.Identity;

namespace Banking.Api.Modules.Applications;

internal static class ReviewerEndpoints
{
    public static void MapReviewer(this WebApplication app)
    {
        var review = app.MapGroup("/api/v1/review").WithTags("Reviewer").RequireAuthorization(policy => policy.RequireRole(PortalRoles.Reviewer));
        review.MapGet("/applications", (HttpContext http, string? status, int? page, int? pageSize, ReviewerWorkflows flow) =>
            flow.Queue(http, status, page, pageSize)).WithName("ReviewerQueue").Produces<ReviewQueueItem[]>();
        review.MapGet("/options", () => new ReviewOptions(ReviewRules.Rejections, ReviewerDocumentWorkflows.Rejections, ReviewRules.ProfileFields))
            .WithName("ReviewerOptions");

        var scoped = review.MapGroup("").AddEndpointFilter<IdentityMutationFilter>();
        scoped.MapGet("/applications/{id:guid}", (HttpContext http, Guid id, ReviewerWorkflows flow) => flow.Detail(http, id))
            .WithName("ReviewerApplicationDetail").Produces<ReviewApplicationDetail>();
        scoped.MapPost("/applications/{id:guid}/claim", (HttpContext http, Guid id, ReviewCommand input, ReviewerWorkflows flow) =>
            flow.Claim(http, id, input)).WithName("ClaimReviewApplication").Produces<ReviewMutation>();
        scoped.MapPost("/applications/{id:guid}/release", (HttpContext http, Guid id, ReviewCommand input, ReviewerWorkflows flow) =>
            flow.Release(http, id, input)).WithName("ReleaseReviewApplication").Produces<ReviewMutation>();
        scoped.MapPost("/applications/{id:guid}/request-info", (HttpContext http, Guid id, RequestApplicationInformation input, ReviewerWorkflows flow) =>
            flow.RequestInfo(http, id, input)).WithName("RequestReviewInformation").Produces<ReviewMutation>();
        scoped.MapPost("/applications/{id:guid}/decision", (HttpContext http, Guid id, ReviewDecision input, ReviewerWorkflows flow) =>
            flow.Decide(http, id, input)).WithName("DecideReviewApplication").Produces<ReviewMutation>();
        scoped.MapPost("/applications/{id:guid}/reveal-pan", (HttpContext http, Guid id, ReviewerWorkflows flow) =>
            flow.RevealPan(http, id)).WithName("RevealApplicationPan").Produces<RevealedPan>().RequireRateLimiting("review-sensitive");
        scoped.MapGet("/documents/{id:guid}/view-url", (HttpContext http, Guid id, ReviewerDocumentWorkflows flow) =>
            flow.ViewUrl(http, id)).WithName("GrantReviewerDocumentView").Produces<DocumentViewGrant>().RequireRateLimiting("review-sensitive");
        scoped.MapPost("/documents/{id:guid}/verify", (HttpContext http, Guid id, ReviewDocumentCommand input, ReviewerDocumentWorkflows flow) =>
            flow.Decide(http, id, input, verify: true)).WithName("VerifyApplicationDocument").Produces<ReviewDocumentResult>();
        scoped.MapPost("/documents/{id:guid}/reject", (HttpContext http, Guid id, ReviewDocumentCommand input, ReviewerDocumentWorkflows flow) =>
            flow.Decide(http, id, input, verify: false)).WithName("RejectApplicationDocument").Produces<ReviewDocumentResult>();
    }

    private sealed record ReviewOptions(PublicRejection[] ApplicationRejections, string[] DocumentRejections, string[] ProfileFields);
}
