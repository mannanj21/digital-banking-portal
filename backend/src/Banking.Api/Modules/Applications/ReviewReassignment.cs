using Banking.Api.Modules.Identity;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Applications;

internal interface IReviewReassignment
{
    Task Requeue(HttpContext http, Guid reviewerId);
}

internal sealed class ReviewReassignment(PortalDbContext db, ApplicationRecords records, TimeProvider clock) : IReviewReassignment
{
    public async Task Requeue(HttpContext http, Guid reviewerId)
    {
        var actor = SessionIdentity.From(http.User)!;
        var assigned = await db.Applications.Where(row => row.AssignedReviewerId == reviewerId &&
            (row.Status == ApplicationStatus.UnderReview || row.Status == ApplicationStatus.InfoRequested))
            .OrderBy(row => row.Id).ToArrayAsync(http.RequestAborted);
        foreach (var app in assigned)
        {
            var previous = app.Status;
            app.AssignedReviewerId = null;
            if (previous == ApplicationStatus.UnderReview)
            {
                app.Status = ApplicationStatus.Submitted;
            }
            app.UpdatedAt = clock.GetUtcNow();
            app.RowVersion++;
            await records.Transition(http, actor, app, previous, "REVIEW_REQUEUED", "Review assignment changed",
                "Your application is available for reassignment to a reviewer.");
        }
    }
}
