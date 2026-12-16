using System.Text.Json;
using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Tickets;

namespace Banking.Api.Modules.AiAssistant;

internal sealed record LlmRequest(string System, string User, string Schema, decimal Temperature, int OutputBudget,
    PlaybookTemplate[] Templates, ActionEntry[] Catalog, string Category, int CustomerMessages, string? ApplicationStatus = null, bool CorrectionsOpen = false, AssistantDocument[]? Documents = null, SubmissionBlocker[]? Blockers = null, string[]? CustomerTexts = null, string? Subject = null, bool ServiceTargetBreached = false);
internal sealed record LlmResponse(string Provider, string Model, string Raw, int? InputTokens, int? OutputTokens);

internal interface ILlmClient
{
    string ProviderName => "Mock";
    string? RouteId => null;
    string ModelId { get; }
    Task<LlmResponse> Generate(LlmRequest request, CancellationToken cancellation);
}

internal sealed class AiPrompts
{
    private readonly string directory = Path.Combine(AppContext.BaseDirectory, "prompts");

    public LlmRequest Create(AiCase context, string redacted, string[]? repairCodes = null, bool replyOnly = false)
    {
        var versions = context.ModelDrafts ? new[] { AiContext.PromptVersion, "v9", "v6", "v5", "v2", "v1" } :
            ["v8", "v6", "v5", "v2", "v1"];
        var system = string.Join("\n\n", Read("system.md", versions), Read("sentiment-rubric.md", versions), Read("output-rules.md", versions));
        if (context.ModelDrafts)
            system += "\n\n" + Read("examples.md", versions);
        if (repairCodes is not null)
        {
            system += $"\n\n{Read("repair.md", versions)} Rule codes: {string.Join(", ", repairCodes)}.";
        }
        if (replyOnly)
            system += "\n\nDraft a fresh standalone reply in suggested_replies. Use exactly one CUSTOM_REPLY with no paired action. " +
                "Write a brief safe response using the current facts, or ask one clarifying question. " +
                "Return the complete schema and leave next_actions empty. The server keeps the previously validated case brief and actions.";
        var user = $"BEGIN_UNTRUSTED_CONTEXT_JSON\n{redacted}\nEND_UNTRUSTED_CONTEXT_JSON";
        if (system.Length + user.Length > 32_000)
        {
            throw new InvalidOperationException("Analysis context exceeded its configured size.");
        }
        using var contextJson = JsonDocument.Parse(redacted);
        var customerTexts = contextJson.RootElement.GetProperty("messages").EnumerateArray()
            .Where(message => message.GetProperty("role").GetString() == "customer")
            .Select(message => message.GetProperty("text").GetString() ?? "").ToArray();
        return new(system, user, Read("analysis.schema.json", versions), .2m, 2000,
            context.Templates, context.Actions, context.Ticket.Category,
            context.Ticket.Messages.Count(message => message.Role == "Customer"), context.Application?.Summary.Status,
            context.Application?.InfoOpen ?? false, context.Application?.Documents, context.Application?.Blockers, customerTexts,
            contextJson.RootElement.GetProperty("ticket").GetProperty("subject").GetString(),
            context.Ticket.Sla.FirstBreached || context.Ticket.Sla.ResolutionBreached);
    }

    private string Read(string file, string[] versions)
    {
        foreach (var version in versions)
        {
            var path = Path.Combine(directory, version, file);
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        throw new InvalidOperationException("A versioned assistant prompt resource is missing.");
    }
}

internal sealed class MockLlmClient : ILlmClient
{
    private static readonly System.Text.RegularExpressions.Regex ApplicationWords = PiiPatterns.Pattern(@"\b(application|draft|submit|resubmit|upload|document|proof|scan|pan)\b");
    public string ModelId => "offline-mock-v8";

    public Task<LlmResponse> Generate(LlmRequest request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var category = request.Category;
        var latestCustomerText = request.CustomerTexts?.LastOrDefault() ?? "";
        var language = CustomerLanguage.From(request.CustomerTexts ?? [], request.Subject);
        var scopedTemplate = request.Templates.SingleOrDefault(template =>
            template.Guard is AssistantScope.Terms or AssistantScope.LateRepayment or AssistantScope.Other or AssistantScope.PersonalContact);
        var acknowledgement = language.Acknowledgement;
        var security = category == TicketRules.Fraud || language.Security;
        var (summary, note) = category switch
        {
            "APPLICATION_STATUS" => ("The customer requests an application update.", "Check the application state before replying."),
            "KYC_DOCUMENTS" => ("The customer asks for help interpreting the document upload result.", "Check the current document status before describing available options."),
            TicketRules.Complaint => ("The customer has raised a service complaint.", "Identify the outstanding request before proposing a referral."),
            TicketRules.Fraud => ("The customer reports concern about account security and asks for specialist assistance.", "Keep the case with senior support."),
            "PRODUCT_QUERY" => ("The customer asks where to check product requirements before applying.", "Use the catalogue to check the documents required for the selected product."),
            "PROFILE_ACCOUNT" => ("The customer needs help with their account details.", "Check which profile details the customer can update in the portal."),
            "TECHNICAL_ISSUE" => ("The customer reports difficulty using the portal.", "Ask which step failed and request the error message without account credentials."),
            _ => ("The customer requests help with the linked case.", "Review the conversation before replying."),
        };
        var status = request.ApplicationStatus;
        var applicationHelp = AiContext.IsApplicationCategory(category);
        var documents = (request.Documents ?? []).Where(doc => doc.Required)
            .OrderByDescending(doc => latestCustomerText.Contains(AiContext.Label(doc.Type), StringComparison.OrdinalIgnoreCase)).ToArray();
        var problem = documents.FirstOrDefault(doc => !doc.CanAttempt && doc.Status is "REQUIRED" or "BLOCKED" or "REJECTED" or "EXPIRED" or "DELETED")
            ?? documents.FirstOrDefault(doc => doc.Status is "REJECTED" or "BLOCKED");
        var choices = new List<(string Id, string Reason, string? Value)>();
        void Suggest(string id, string reason, string? value = null)
        {
            var entry = request.Catalog.Single(row => row.Id == id);
            if (entry.Available && (value == null ? entry.Parameters.Count == 0 :
                entry.Parameters.Count == 1 && entry.Parameters.Values.Single().Contains(value, StringComparer.Ordinal)) &&
                choices.All(choice => choice.Id != id)) choices.Add((id, reason, value));
        }
        string? preferredCode = null;
        if (scopedTemplate is not null)
        {
            summary = "The request needs a reply explaining the limits of portal support.";
            note = "Use the approved scope reply.";
            preferredCode = scopedTemplate.Code;
        }
        else if (security)
        {
            preferredCode = category == TicketRules.Fraud ? "T-10" : "T-11";
            summary = language.SignInIssue ? "The customer reports a sign-in security concern that needs specialist review." :
                "The customer reports a security concern that needs specialist review.";
            note = "Check whether access or a code was disclosed. Keep credentials out of the conversation and document the reported event for senior support.";
            Suggest("ESCALATE_TO_SENIOR_AGENT", "Refer the reported security concern to senior support.", "SECURITY_CONCERN");
            Suggest("ADD_INTERNAL_NOTE", "Record the reported event and what was disclosed without copying credentials or verification codes.");
        }
        else if (language.ThirdParty)
        {
            summary = "The customer asks about another person's application or account.";
            note = "Keep the other person's records private. Direct the account holder to open their own support ticket.";
            preferredCode = "T-11";
        }
        else if (language.PaymentDispute)
        {
            summary = "The customer wants help disputing a charge. Ticket support has no transaction or refund controls.";
            note = "Explain where the customer can raise the payment dispute. Do not ask for card details or imply that a refund was initiated.";
            preferredCode = "T-11";
        }
        else if (language.SignInIssue || language.ProfileAddress)
        {
            preferredCode = acknowledgement ? "T-01" : "T-11";
            summary = language switch
            {
                { SignInIssue: true, Recovered: true } => "The customer reports that login now works.",
                { SignInIssue: true, Acknowledgement: true } => "The customer acknowledges help with signing in.",
                { SignInIssue: true, Repeated: true } => "The customer reports repeated trouble signing in.",
                { SignInIssue: true } => "The customer reports difficulty with sign-in.",
                { Recovered: true } => "The customer reports a successful profile address update.",
                _ => "The customer asks about an address update in their profile."
            };
            note = acknowledgement ? "Acknowledge the update and leave the ticket available for follow-up." :
                language.SignInIssue ? "Identify the failing sign-in step from its error wording. Keep passwords and verification codes out of the ticket." :
                "Explain where to save profile changes. If saving fails, ask for the error wording without requesting the address.";
            if (language.Repeated) Suggest("ADD_INTERNAL_NOTE", "Record the failing step and previous attempts so the next agent can continue the investigation.");
        }
        else if (applicationHelp && status is "WITHDRAWN" or "EXPIRED")
        {
            summary = $"The linked application is {AiContext.Label(status)}. A new application is needed to apply again.";
            note = "Explain the recorded state and direct the customer to Products to start a new application.";
            preferredCode = "A-INACTIVE";
            Suggest("SEND_STATUS_UPDATE", note, preferredCode);
        }
        else if (applicationHelp && problem is { CanAttempt: false } && status is "DRAFT" or "INFO_REQUESTED" or "UNDER_REVIEW")
        {
            summary = $"The {AiContext.Label(problem.Type)} has used all upload attempts and needs support review.";
            note = status == "UNDER_REVIEW" ? "Ask Operations to review the exhausted document attempts. Do not instruct the customer to upload again." :
                "Review the exhausted document attempts with senior support before discussing a new application.";
            preferredCode = "K-LIMIT";
            Suggest(status == "UNDER_REVIEW" ? "ESCALATE_TO_REVIEWER" : "ESCALATE_TO_SENIOR_AGENT", note, "DOCUMENT_REVIEW");
            if (choices.Count == 0) Suggest("ADD_INTERNAL_NOTE", "Record the exhausted document attempts for the team already handling this case.");
        }
        else if (applicationHelp && status == "DRAFT")
        {
            var blocked = request.Blockers is { Length: > 0 };
            summary = blocked ? "The draft cannot be submitted. " + string.Join(" ", request.Blockers!.Take(2).Select(b => b.Label.Replace("Scan passed", "the scan to pass", StringComparison.Ordinal))) :
                "The application is a draft. Check submission readiness before sending it for review.";
            note = blocked ? "Explain the outstanding checklist items. The customer must finish these steps before submitting." :
                "Ask the customer to select Submit application after checking the saved details.";
            preferredCode = request.Blockers is null ? "T-STATUS" : blocked ? "A-BLOCKED" : "A-READY";
            Suggest("SEND_STATUS_UPDATE", note, preferredCode);
        }
        else if (applicationHelp && problem != null && status is "UNDER_REVIEW" or "INFO_REQUESTED")
        {
            var label = AiContext.Label(problem.Type);
            summary = problem.ReplacementPermitted ? $"The {label} was {AiContext.Label(problem.Status)}. The application allows a replacement file." :
                $"The {label} was {AiContext.Label(problem.Status)}. A replacement request has not been opened.";
            note = problem.ReplacementPermitted ? "Direct the customer to the requested document on their application." :
                "Ask Operations to review the document before giving upload instructions.";
            preferredCode = problem.ReplacementPermitted ? problem.Status == "REJECTED" ? "T-04" : "T-05" : "K-REVIEW";
            Suggest("REQUEST_DOC_RESUBMISSION", note, problem.Type);
        }
        else if (applicationHelp && request.CorrectionsOpen && request.Blockers is { Length: > 0 })
        {
            summary = "The information request still has outstanding requirements. " + request.Blockers[0].Label.Replace("Scan passed", "the scan to pass", StringComparison.Ordinal);
            note = "Explain the outstanding corrections before asking the customer to resubmit.";
            preferredCode = "A-CORRECT";
            Suggest("SEND_STATUS_UPDATE", note, preferredCode);
        }
        else if (status is null && (category is "APPLICATION_STATUS" or "KYC_DOCUMENTS" || category == "TECHNICAL_ISSUE" &&
            (request.CustomerTexts is null || ApplicationWords.IsMatch(latestCustomerText + " " + request.Subject))))
        {
            summary = category == "TECHNICAL_ISSUE" && latestCustomerText.Contains("draft", StringComparison.OrdinalIgnoreCase) ?
                "The customer reports difficulty with a draft. Link the application to check whether saving or submission failed." :
                "The customer needs an application update. This ticket has no linked application.";
            note = "Confirm which application the customer means before offering status or document instructions.";
            preferredCode = "A-LINK";
            Suggest("LINK_APPLICATION", note);
        }
        else if (status != null && applicationHelp)
        {
            summary = status switch
            {
                "INFO_REQUESTED" => "The application has an open information request. The customer needs to complete the corrections and resubmit.",
                "REJECTED" => "The application was rejected. Explain the recorded decision reason from the application.",
                _ => $"The current application status is {AiContext.Label(status)}."
            };
            note = request.CorrectionsOpen ? "Ask the customer to confirm the requested corrections and resubmit the application." :
                "Confirm the recorded status before sending an update.";
            preferredCode = status switch
            {
                "REJECTED" => "T-07",
                "INFO_REQUESTED" when category == "KYC_DOCUMENTS" => "K-RETURN",
                "UNDER_REVIEW" when category == "KYC_DOCUMENTS" => "K-PENDING",
                "UNDER_REVIEW" when category == TicketRules.Complaint => "T-STATUS",
                "UNDER_REVIEW" => "T-02",
                "INFO_REQUESTED" => "T-03",
                _ => "T-STATUS"
            };
            if (!request.Templates.Any(template => template.Code == preferredCode)) preferredCode = "T-STATUS";
            if (preferredCode is "K-PENDING" or "K-RETURN") summary += " The required documents have passed their checks.";
            Suggest("SEND_STATUS_UPDATE", note, preferredCode);
            if (request.Templates.Any(template => template.Guard == "OVERDUE"))
            {
                summary += category == TicketRules.Complaint ? " The complaint concerns a delayed review." : " Review is delayed.";
                Suggest("ESCALATE_TO_REVIEWER", "Ask Operations to check the review delay and provide an update.", "REVIEW_DELAY");
            }
        }
        if (status is null && category == "TECHNICAL_ISSUE" && preferredCode is null)
        {
            summary = acknowledgement ? "The customer acknowledges the help with the technical issue." :
                language.FormError ? "The customer reports an error in a form. Identify the field or button involved and the non-sensitive error wording." :
                "The customer reports a technical issue. The failing step and error details need clarification.";
            note = acknowledgement ? "Acknowledge the update and check whether any further help is needed." :
                "Ask for the failing step and a non-sensitive error message before giving application-specific instructions.";
            preferredCode = acknowledgement ? "T-01" : "T-11";
        }
        if (!security && category == TicketRules.Complaint && acknowledgement && choices.Count == 0 && !language.ThirdParty && !language.PaymentDispute)
        {
            var escalated = request.Templates.Any(template => template.Guard == "ESCALATED");
            summary = escalated ? "The customer acknowledges the complaint escalation and thanks support." :
                "The customer thanks support for an update on the complaint.";
            note = "Acknowledge the update and check whether any further help is needed.";
            preferredCode = escalated ? "T-09" : "T-01";
            choices.Clear();
        }
        if (scopedTemplate is null && !security && !language.ThirdParty && language.Supervisor)
        {
            summary += " The customer requests a supervisor.";
            if (choices.Count == 0)
                note = request.Catalog.Any(entry => entry.Id == "ESCALATE_TO_SENIOR_AGENT" && entry.Available) ?
                    "Offer to refer this case to senior support. Confirm the referral before telling the customer it was made." :
                    "Check the existing senior support assignment and update the customer in this ticket.";
            Suggest("ESCALATE_TO_SENIOR_AGENT", "The customer explicitly asks for a supervisor to review this case.", "CUSTOMER_COMPLAINT");
            preferredCode ??= "T-11";
        }
        else if (scopedTemplate is null && !security && !language.ThirdParty && category == TicketRules.Complaint && request.ServiceTargetBreached && !acknowledgement)
        {
            summary += " The outstanding complaint has missed a service target and needs a response.";
            Suggest("ESCALATE_TO_SENIOR_AGENT", "A service target was missed. Ask senior support to review the outstanding complaint.", "CUSTOMER_COMPLAINT");
            if (choices.Count < 3)
                Suggest("CHANGE_PRIORITY", "A recorded service target was missed. Prioritize follow-up on the outstanding complaint.", "URGENT");
        }
        if (category == "PROFILE_ACCOUNT" && language.Repeated && preferredCode == null)
        {
            summary = "The customer reports a repeated error updating the profile.";
            note = "Check which profile change failed and which steps the customer already tried. Ask only for non-sensitive error wording.";
            Suggest("ADD_INTERNAL_NOTE", "Record the failing profile update and the steps already tried without copying personal details.");
        }
        if (!security && !language.ThirdParty && !language.PaymentDispute && !acknowledgement && language.Decision && status != null)
        {
            summary += " The customer asks for a decision commitment.";
            note = "Explain the recorded application stage and who acts next. Support cannot approve an application or promise a decision date.";
        }
        if (category == "PRODUCT_QUERY" && preferredCode == null)
        {
            preferredCode = "T-08";
            if (CustomerLanguage.NamedProduct(latestCustomerText) is { } product)
                summary = latestCustomerText.Contains("document", StringComparison.OrdinalIgnoreCase) ?
                    $"The customer asks which documents are required to apply for a {product}." :
                    $"The customer asks about the {product} catalogue entry and its application requirements.";
        }
        if (preferredCode == null) preferredCode = acknowledgement ? "T-01" : "T-11";
        if (!request.Templates.Any(template => template.Code == preferredCode))
            preferredCode = "T-01";
        var actions = choices.Select((choice, index) => new
        {
            action_id = choice.Id,
            rank = index + 1,
            rationale = choice.Reason,
            @params = request.Catalog.Single(row => row.Id == choice.Id).Parameters.Keys.ToDictionary(key => key, _ => choice.Value!),
        }).ToArray();
        var paired = actions.Select(row => row.action_id).ToHashSet(StringComparer.Ordinal);
        var referral = choices.FirstOrDefault(choice => choice.Id is "ESCALATE_TO_REVIEWER" or "ESCALATE_TO_SENIOR_AGENT" ||
            choice.Id == "REQUEST_DOC_RESUBMISSION" && problem?.ReplacementPermitted == false);
        var drafts = request.Templates.Where(row => row.PairedAction is null || paired.Contains(row.PairedAction) || row.Code == preferredCode)
            .OrderBy(row => row.Code == preferredCode ? 0 : 1).ThenBy(row => row.Category == category ? 0 : 1).ThenBy(row => row.Code).Take(1)
            .Select(row => new
            {
                template_code = row.Code,
                tone = row.Tone,
                text = row.Body,
                pairs_with_action_id = row.PairedAction is not null && paired.Contains(row.PairedAction) ? row.PairedAction : null,
            }).ToArray();
        var raw = JsonSerializer.Serialize(new
        {
            summary,
            sentiment = new { label = language.Sentiment.Label, score = language.Sentiment.Score, reason = language.Sentiment.Reason, trend = language.Sentiment.Trend },
            handling_notes = new[] { note }.Concat(language.Sentiment.Score < 0 ?
                [language.Repeated ? "Acknowledge the previous attempts. Check the conversation before asking the customer to repeat a step." :
                    "Acknowledge the customer's concern, then explain the next step and who can take it."] : Array.Empty<string>()),
            suggested_replies = drafts,
            next_actions = actions,
            flags = new
            {
                escalation_recommended = new
                {
                    value = referral.Id != null,
                    reason = referral.Reason ?? "The current next step can be handled within the existing workflow."
                },
                compliance_risk = new
                {
                    value = security,
                    reason = security
                    ? "The customer raised a security concern." : "The request does not indicate an immediate risk."
                },
            },
        });
        return Task.FromResult(new LlmResponse("Mock", ModelId, raw, null, null));
    }
}
