using System.Text.Json;
using Banking.Api.Modules.Documents;
using Banking.Api.Modules.Products;
using Banking.Api.Modules.Profiles;

namespace Banking.Api.Modules.Applications;

internal static class ApplicationSupportState
{
    public static AssistantDocument[] DocumentSlots(RequiredProductDocument[] requirements, DocumentReadiness[] history,
        string status, string[] requested)
    {
        return requirements.Select(required =>
        {
            var versions = history.Where(doc => doc.DocumentType == required.DocumentType).ToArray();
            var current = versions.SingleOrDefault(doc => doc.IsCurrent);
            var attempts = versions.Select(doc => doc.AttemptNo).DefaultIfEmpty(0).Max();
            var canAttempt = attempts < 3;
            return new AssistantDocument(required.DocumentType, current?.Status ?? "REQUIRED",
                canAttempt && (status == ApplicationStatus.Draft || status == ApplicationStatus.InfoRequested &&
                    requested.Contains(required.DocumentType, StringComparer.Ordinal)), canAttempt, required.IsMandatory);
        }).OrderBy(doc => doc.Type, StringComparer.Ordinal).ToArray();
    }

    public static SubmissionBlocker[] Blockers(BankingApplication app, ProductDetail product, AssistantDocument[] slots,
        DocumentReadiness[] history, ApplicationProfileFacts? profile, ApplicationInfoRequest? request, DateTimeOffset now)
    {
        if (app.Status is not (ApplicationStatus.Draft or ApplicationStatus.InfoRequested)) return [];
        var blockers = new List<SubmissionBlocker>();
        foreach (var doc in slots.Where(doc => doc.Required && doc.Status is not (KycStatus.Clean or KycStatus.Verified)))
        {
            var label = doc.Type.ToLowerInvariant().Replace('_', ' ');
            var instruction = doc.Status switch
            {
                KycStatus.Uploading => $"Finish the {label} upload or check the existing upload.",
                KycStatus.Scanning => $"Wait for the {label} scan to finish.",
                _ when !doc.CanAttempt => $"Contact support about the exhausted {label} upload attempts.",
                _ when doc.ReplacementPermitted => $"Upload {label} through this application and wait for Scan passed.",
                _ => $"Ask Operations to review the {label} replacement request."
            };
            blockers.Add(new("DOCUMENT_" + doc.Type, instruction));
        }
        using var form = JsonDocument.Parse(app.FormData);
        if (ProductFormValidation.Validate(product.FormSchema, form.RootElement).Count > 0)
            blockers.Add(new("FORM_INCOMPLETE", "Complete or correct the required application fields and save the changes."));
        var complete = app.Status == ApplicationStatus.Draft ? profile is { IsComplete: true, DateOfBirth: not null } :
            profile is not null && ReviewRules.Complete(profile);
        if (!complete)
            blockers.Add(new("PROFILE_INCOMPLETE", "Complete the required profile details."));
        if (profile?.DateOfBirth is { } birth && birth > ProfileRules.IndiaDate(now).AddYears(-product.Eligibility.MinimumAge))
            blockers.Add(new("AGE_NOT_ELIGIBLE", "Review the product age requirement. This application cannot be submitted with the current profile."));
        if (app.Status == ApplicationStatus.InfoRequested && request is null)
            blockers.Add(new("REQUESTED_INFORMATION_PENDING", "Ask Operations to restore the information request before resubmitting."));
        if (request is not null)
        {
            if (app.AssignedReviewerId is null)
                blockers.Add(new("REVIEW_REASSIGNMENT_PENDING", "Ask Operations to restore the reviewer assignment before resubmitting."));
            if (request.RequestedFields.Any(field => field.StartsWith("form.", StringComparison.Ordinal) &&
                !request.CompletedFormFields.Contains(field, StringComparer.Ordinal)))
                blockers.Add(new("CORRECTIONS_PENDING", "Complete and save the fields named in the information request."));
            var baselines = JsonSerializer.Deserialize<Dictionary<string, int>>(request.DocumentBaselines)!;
            foreach (var baseline in baselines.Where(baseline => !history.Any(doc => doc.IsCurrent &&
                doc.DocumentType == baseline.Key && doc.AttemptNo > baseline.Value && doc.Status == KycStatus.Clean)))
            {
                if (!blockers.Any(blocker => blocker.Code == "DOCUMENT_" + baseline.Key))
                    blockers.Add(new("DOCUMENT_" + baseline.Key,
                        $"Replace the requested {baseline.Key.ToLowerInvariant().Replace('_', ' ')} and wait for Scan passed."));
            }
        }
        return blockers.ToArray();
    }
}
