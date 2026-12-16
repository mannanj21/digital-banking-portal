using System.Text.Json;
using Banking.Api.Foundation;
using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Documents;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Profiles;
using Banking.Api.Modules.Tickets;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.AiAssistant;

internal sealed record ActionEntry(string Id, bool Available, string Reason, Dictionary<string, string[]> Parameters)
{
    public bool Allows(IReadOnlyDictionary<string, string> values) => Available && values.Count == Parameters.Count &&
        Parameters.All(parameter => values.TryGetValue(parameter.Key, out var value) && parameter.Value.Contains(value, StringComparer.Ordinal));
}

internal sealed record AiCase(AssistantTicket Ticket, AssistantApplication? Application, bool Approved, bool Active,
    KnownPii[] Known, IReadOnlyDictionary<string, string> Facts, int? TenureMonths, string[] ProductsHeld, bool ReviewDelayed,
    DateOnly IndiaDate, ActionEntry[] Actions, PlaybookTemplate[] Templates, PlaybookPolicy[] Policies,
    string ContextKey, string PlaybookVersion, string[]? SafetyCanaries = null, bool ModelDrafts = false,
    string? Scope = null);

internal sealed class AiContext(AssistantTicketSource tickets, ISupportApplications applications, IApplicationProfiles profiles,
    AssistantIdentityFacts identity, PortalDbContext db, IConfiguration config, TimeProvider clock, ILlmClient provider)
{
    public const string PromptVersion = "v10";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<AiCase?> Get(Guid agent, Guid id, CancellationToken cancellation)
    {
        var ticket = await tickets.Get(agent, id, cancellation);
        if (ticket is null)
        {
            return null;
        }
        var app = ticket.ApplicationId is { } linked ? await applications.ForAssistant(ticket.CustomerId, linked, cancellation) : null;
        var profile = await profiles.Get(ticket.CustomerId, cancellation);
        var joined = await identity.Joined(ticket.CustomerId, cancellation);
        var approved = joined.HasValue && IdentityInput.ValidEmail(profile?.Email);
        var modelDrafts = provider is not MockLlmClient;
        var active = TicketRules.ActiveStates.Contains(ticket.Status, StringComparer.Ordinal);
        var now = clock.GetUtcNow();
        var indiaDate = ProfileRules.IndiaDate(now);
        var age = joined.HasValue ? (int?)Math.Max(0, (now - joined.Value).TotalDays / 30.4375) : null;
        var held = await applications.ApprovedProducts(ticket.CustomerId, cancellation);
        var delayed = app?.Summary is { Status: ApplicationStatus.UnderReview or ApplicationStatus.InfoRequested, SubmittedAt: { } started }
            && now - started > TimeSpan.FromDays(5);
        var facts = Facts(ticket, app, profile, config);
        var documentTypes = app?.Documents ?? [];
        var known = new KnownPii[]
        {
            new("PERSON", profile?.FullName), new("PERSON", facts.GetValueOrDefault("customer_first_name")),
            new("PERSON", await identity.DisplayName(agent, cancellation)), new("EMAIL", profile?.Email),
            new("PHONE", profile?.Mobile), new("PAN", profile?.PanLast4), new("AADHAAR", profile?.AadhaarLast4),
            new("ADDRESS", profile?.AddressLine1), new("ADDRESS", profile?.AddressLine2), new("POSTCODE", profile?.PinCode),
            new("REFERENCE", ticket.Reference), new("REFERENCE", app?.Summary.ReferenceNo),
        };
        var applicationHelp = modelDrafts || IsApplicationCategory(ticket.Category);
        var templates = await db.PlaybookTemplates.AsNoTracking()
            .Where(row => row.IsActive && (row.Category == ticket.Category || row.Category == "GENERAL" || applicationHelp && app != null &&
                (row.Category == "KYC_DOCUMENTS" || row.Category == "APPLICATION_STATUS")))
            .OrderBy(row => row.Code).ToArrayAsync(cancellation);
        var policies = await db.PlaybookPolicies.AsNoTracking().Where(row => row.IsActive).OrderBy(row => row.Code).ToArrayAsync(cancellation);
        var version = WorkflowCommands.Fingerprint("PLAYBOOK", new { templates, policies });
        var reviewReasons = app is not null ? await tickets.OpenReviewerReasons(app.Summary.Id, cancellation) : [];
        var eligible = templates.Where(template => Eligible(template, ticket, app, facts, delayed, active, modelDrafts)).ToArray();
        var scope = modelDrafts ? null : AssistantScope.Detect(ticket);
        if (!modelDrafts)
            eligible = AssistantScope.Templates(CustomerLanguage.Tailor(eligible, ticket), scope, app?.Summary.Status, facts);
        var choices = ticket.ApplicationId is null && (await applications.List(ticket.CustomerId, 1, cancellation)).Length > 0;
        var actions = Catalog(ticket, app, active, eligible, documentTypes, reviewReasons, choices);
        var key = WorkflowCommands.Fingerprint("ANALYSIS_CONTEXT", new
        {
            ticket.Version,
            ticket.Status,
            ticket.Priority,
            ticket.EscalationLevel,
            ticket.Sla,
            ticket.Escalations,
            ticket.MessageCount,
            app,
            approved,
            modelDrafts,
            scope,
            age,
            held,
            ticket.RecentTicketCategories,
            indiaDate,
            delayed,
            facts,
            actions,
            provider.ProviderName,
            provider.ModelId,
            provider.RouteId,
            GeminiFallback = provider.ProviderName == "Groq" && config.GetValue<bool>("Gemini:Enabled") ? GeminiClient.Model : null,
            PromptVersion,
            RedactionVersion = AiRedactor.Version,
            version,
        });
        return new(ticket, app, approved, active, known, facts, age, held, delayed, indiaDate, actions, eligible, policies, key, version,
            ModelDrafts: modelDrafts, Scope: scope);
    }

    public static string ProviderContext(AiCase data, string[] redacted, DateTimeOffset now, string? redactedCorrection = null)
    {
        var transcript = AssistantTranscript.Build(data.Ticket, redacted, now);
        return JsonSerializer.Serialize(new
        {
            ticket = new
            {
                data.Ticket.Category,
                data.Ticket.Status,
                data.Ticket.Priority,
                data.Ticket.EscalationLevel,
                data.Ticket.Sla.Paused,
                data.Ticket.Sla.FirstAtRisk,
                data.Ticket.Sla.FirstBreached,
                data.Ticket.Sla.ResolutionAtRisk,
                data.Ticket.Sla.ResolutionBreached,
                escalations = data.Ticket.Escalations.TakeLast(10).Select(row => new { row.Kind, row.ReasonCode, resolved = row.ResolvedAt.HasValue }),
                ageHours = Hours(now - data.Ticket.CreatedAt),
                subject = redacted[0],
                reference = "{{ticket_ref}}",
            },
            transcript.Messages,
            transcript.OlderMessagesOmitted,
            transcript.EarlierContext,
            answerScope = data.ModelDrafts ? null : data.Scope ?? "PORTAL_WORKFLOW",
            application = data.Application is { } application ? new
            {
                application.ProductCode,
                application.Summary.Status,
                application.Summary.RejectionCode,
                application.InfoOpen,
                application.RequestedDocumentTypes,
                application.RequestedFields,
                publicCorrectionMessage = redactedCorrection,
                reviewHistory = application.RecentHistory?.Select(row => new { row.FromStatus, row.ToStatus, row.ActorRole, hoursAgo = Hours(now - row.CreatedAt) }),
                reviewDelayed = data.ReviewDelayed,
                submittedHoursAgo = application.Summary.SubmittedAt is { } submitted ? Hours(now - submitted) : (int?)null,
                decidedHoursAgo = application.Summary.DecidedAt is { } decided ? Hours(now - decided) : (int?)null,
                documents = application.Documents.Select(row => new { row.Type, row.Status, row.Required, row.ReplacementPermitted, uploadLimitReached = !row.CanAttempt }),
                submissionBlockers = application.Blockers,
            } : null,
            customer = new
            {
                data.TenureMonths,
                approvedProducts = data.ProductsHeld,
                recentTicketCategories = data.Ticket.RecentTicketCategories,
                priorTickets = data.Ticket.RecentTicketCategories.Values.Sum()
            },
            catalog = data.Actions,
            playbook = new { version = data.PlaybookVersion, data.Templates, data.Policies },
            constants = new
            {
                currentIndiaDate = data.IndiaDate,
                reviewTargetDays = 5,
                approvedPlaceholders = data.Facts.Keys.Concat(new[] { "document_type_label", "document_status_label" })
            },
        }, Json);
    }

    private static int Hours(TimeSpan duration) => (int)Math.Max(0, duration.TotalHours);

    internal static Dictionary<string, string> Facts(AssistantTicket ticket, AssistantApplication? app, ApplicationProfileFacts? profile, IConfiguration config)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ticket_ref"] = ticket.Reference,
            ["review_timeline_days"] = "5",
            ["support_signature"] = "Support team",
        };
        if (profile?.FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { Length: <= 32 } name &&
            char.IsLetter(name[0]) && name.All(character => char.IsLetter(character) || character is '-' or '\'' or '’'))
        {
            facts["customer_first_name"] = name;
        }
        if (Uri.TryCreate(config["Portal:Origin"], UriKind.Absolute, out var origin) &&
            (origin.Scheme == "https" || origin.Scheme == "http" && origin.IsLoopback))
        {
            facts["portal_link"] = new Uri(origin, "/products").AbsoluteUri;
        }
        if (app is not null)
        {
            facts["application_ref"] = app.Summary.ReferenceNo;
            facts["application_status_label"] = Label(app.Summary.Status);
            facts["product_name"] = app.Summary.ProductName;
            if (app.Blockers is { Length: > 0 })
                facts["submission_blockers_label"] = string.Join(" ", app.Blockers.Select(blocker => blocker.Label));
            if (app.Summary.SubmittedAt is { } date)
            {
                facts["application_submission_date"] = ProfileRules.IndiaDate(date).ToString("dd MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
            }
            if (app.InfoOpen)
            {
                facts["pending_info_request_type"] = "requested application corrections";
            }
            if (app.Summary.Status == ApplicationStatus.Rejected && ReviewRules.Rejection(app.Summary.RejectionCode) is { } rejection)
            {
                facts["rejection_reason_label"] = rejection.Label;
            }
        }
        if (ticket.Escalations.Length > 0)
        {
            facts["escalation_status_label"] = ticket.Escalations.Any(row => row.ResolvedAt is null) ? "open" : "resolved";
        }
        return facts;
    }

    internal static bool Eligible(PlaybookTemplate template, AssistantTicket ticket, AssistantApplication? app,
        Dictionary<string, string> facts, bool delayed, bool active, bool modelDrafts = false) => (template.Guard switch
        {
            "DRAFT_BLOCKED" => active && (modelDrafts || IsApplicationCategory(ticket.Category)) && app?.Summary.Status == ApplicationStatus.Draft && app.Blockers is { Length: > 0 },
            "DRAFT_READY" => active && (modelDrafts || IsApplicationCategory(ticket.Category)) && app?.Summary.Status == ApplicationStatus.Draft && app.Blockers is { Length: 0 },
            "CORRECTIONS_BLOCKED" => active && (modelDrafts || IsApplicationCategory(ticket.Category)) && app?.InfoOpen == true && app.Blockers is { Length: > 0 },
            "APPLICATION_INACTIVE" => active && (modelDrafts || IsApplicationCategory(ticket.Category)) && app?.Summary.Status is ApplicationStatus.Withdrawn or ApplicationStatus.Expired,
            "APPLICATION_UNLINKED" => active && app is null && (modelDrafts || ticket.Category is "APPLICATION_STATUS" or "KYC_DOCUMENTS" or "TECHNICAL_ISSUE"),
            "DOCUMENT_LIMIT" => active && app?.Documents.Any(d => d.Required && !d.CanAttempt && d.Status is "REQUIRED" or KycStatus.Blocked or KycStatus.Rejected or "EXPIRED" or "DELETED") == true,
            "DOCUMENT_REVIEW" => active && app?.Documents.Any(d => d.CanAttempt && !d.ReplacementPermitted && d.Status is KycStatus.Rejected or KycStatus.Blocked) == true && app.Summary.Status == ApplicationStatus.UnderReview,
            "RETURN_CORRECTIONS" => active && app?.InfoOpen == true && app.Blockers is not { Length: > 0 } && AllScanned(app),
            "CLEAN_REVIEW" => active && app?.Summary.Status == ApplicationStatus.UnderReview && AllScanned(app),
            "GREETING" => active,
            "UNDER_REVIEW" => active && app?.Summary.Status == ApplicationStatus.UnderReview,
            "INFO" => active && app?.InfoOpen == true,
            "REJECTED_DOCUMENT" => active && app?.Documents.Any(row => row.ReplacementPermitted && row.Status == KycStatus.Rejected) == true,
            "BLOCKED_DOCUMENT" => active && app?.Documents.Any(row => row.ReplacementPermitted && row.Status == KycStatus.Blocked) == true,
            "OVERDUE" => active && delayed,
            "REJECTED" => active && facts.ContainsKey("rejection_reason_label"),
            "CATALOGUE" => active && facts.ContainsKey("portal_link"),
            "ESCALATED" => active && ticket.Escalations.Length > 0,
            "FRAUD" => active && ticket.Category == TicketRules.Fraud,
            "CLARIFY" => active && ticket.Messages.LastOrDefault()?.Role == PortalRoles.Customer,
            "RESOLVED" => ticket.Status == TicketRules.Resolved,
            "GENERIC_STATUS" => active && app is not null,
            _ => false,
        });

    private static bool AllScanned(AssistantApplication app) => app.Documents.Length > 0 &&
        app.Documents.Where(d => d.Required).All(d => d.Status is KycStatus.Clean or KycStatus.Verified);

    internal static ActionEntry[] Catalog(AssistantTicket ticket, AssistantApplication? app, bool active,
        PlaybookTemplate[] eligible, AssistantDocument[] documents, string[] reviewReasons, bool hasChoices)
    {
        var canReview = active && app?.Summary.Status is ApplicationStatus.Submitted or ApplicationStatus.UnderReview;
        var reviewerReasons = canReview ? TicketRules.Reasons.Except(reviewReasons).ToArray() : [];
        var replacements = active ? documents.Where(doc => doc.Status is KycStatus.Blocked or KycStatus.Rejected &&
            (doc.ReplacementPermitted || doc.CanAttempt && reviewerReasons.Contains("DOCUMENT_REVIEW"))).Select(doc => doc.Type).ToArray() : [];
        var statusTemplates = active && app is not null ? eligible.Where(row => row.PairedAction == "SEND_STATUS_UPDATE" ||
            row.Guard is "RETURN_CORRECTIONS" or "CLEAN_REVIEW")
            .Select(row => row.Code).ToArray() : [];
        var allowedPriorities = active && ticket.Category != TicketRules.Fraud ? TicketRules.Priorities.Where(row => row != ticket.Priority).ToArray() : [];
        var compliance = active ? TicketRules.Reasons.Except(ticket.Escalations.Where(row => row.Kind == TicketEscalations.Compliance &&
            row.ResolvedAt is null).Select(row => row.ReasonCode)).ToArray() : [];
        return
        [
            Options("REQUEST_DOC_RESUBMISSION", "No replaceable current document or reviewer route.", "doc_type", replacements),
            Options("SEND_STATUS_UPDATE", "No eligible linked status draft.", "template_code", statusTemplates),
            Options("ESCALATE_TO_REVIEWER", "No eligible application or remaining escalation reason.", "reason_code", reviewerReasons),
            Options("ESCALATE_TO_SENIOR_AGENT", "Ticket is inactive or already in senior support.", "reason_code", active && ticket.EscalationLevel == 0 ? TicketRules.Reasons : []),
            Options("CHANGE_PRIORITY", "Priority is fixed by state or fraud policy.", "priority", allowedPriorities),
            Intent("ADD_INTERNAL_NOTE", ticket.Status != TicketRules.Closed, "Ticket is closed."),
            Intent("LINK_APPLICATION", active && ticket.ApplicationId is null && hasChoices, "No eligible unlinked ticket and application."),
            Options("FLAG_COMPLIANCE_RISK", "Ticket is inactive or equivalent flags already exist.", "reason_code", compliance),
            Intent("CLOSE_TICKET", ticket.Status == TicketRules.Resolved, "AI close recommendations require a resolved ticket."),
        ];
    }

    private static ActionEntry Options(string id, string unavailable, string key, string[] values)
        => new(id, values.Length > 0, values.Length > 0 ? "Available." : unavailable, new() { [key] = values });
    private static ActionEntry Intent(string id, bool available, string unavailable)
        => new(id, available, available ? "Available." : unavailable, []);

    internal static bool IsApplicationCategory(string category) =>
        category is "APPLICATION_STATUS" or "KYC_DOCUMENTS" or "TECHNICAL_ISSUE" or "COMPLAINT";

    public static string Label(string code) => code.ToLowerInvariant().Replace('_', ' ');
}
