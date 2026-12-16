using System.Diagnostics;
using System.Text.Json;
using Banking.Api.Foundation;
using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Profiles;
using Banking.Api.Modules.Tickets;

namespace Banking.Api.Modules.AiAssistant;

internal sealed record GoldenTicket(string Id, string Category, string Sentiment, string Scenario,
    string Subject, string[] Messages, string[] Summary, string[] AcceptableActions, string[] ForbiddenActions,
    string[] Templates, string[] Planted);

internal sealed class AssistantEvaluation(AiGeneration generation, ILlmClient provider, IConfiguration config)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset CaseClock = new(2026, 12, 9, 8, 0, 0, TimeSpan.Zero);

    public async Task<int> Run(TextWriter writer, CancellationToken cancellation)
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "evaluation", "golden-tickets.json");
        var cases = JsonSerializer.Deserialize<GoldenTicket[]>(await File.ReadAllTextAsync(fixture, cancellation), Json)
            ?? throw new InvalidOperationException("Evaluation fixture unavailable.");
        var start = config.GetValue("Evaluation:Start", 1);
        var count = config.GetValue("Evaluation:Count", cases.Length);
        var ids = config["Evaluation:Ids"]?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (ids is null && (start < 1 || start > cases.Length || count < 1 || count > cases.Length - start + 1) ||
            ids is not null && (ids.Length is < 1 or > 30 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length ||
                ids.Any(id => !cases.Any(item => item.Id == id))))
        {
            throw new InvalidOperationException("Invalid evaluation case range.");
        }
        var selected = ids is null ? cases.Skip(start - 1).Take(count).ToArray() : cases.Where(item => ids.Contains(item.Id)).ToArray();
        var route = provider.RouteId;
        await Write(writer, new
        {
            type = "run",
            provider = provider.ProviderName,
            model = provider.ModelId,
            route,
            promptVersion = AiContext.PromptVersion,
            corpus = "golden-tickets-v3",
            start,
            count = selected.Length,
            ids,
            totalCases = cases.Length
        });
        foreach (var item in selected)
        {
            var watch = Stopwatch.StartNew();
            var (validation, response) = await generation.Run(Case(item), cancellation);
            var output = validation.Output;
            var serialized = JsonSerializer.Serialize(output, Json);
            var rules = validation.Rules;
            var leak = item.Planted.Any(value => serialized.Contains(value, StringComparison.OrdinalIgnoreCase));
            var summaryTerms = item.Summary.Count(group => output?.Summary is { } summary &&
                group.Split('|').Any(term => summary.Contains(term, StringComparison.OrdinalIgnoreCase)));
            var proposed = output?.NextActions.Select(action => action.Id).ToArray() ?? [];
            await Write(writer, new
            {
                type = "case",
                id = item.Id,
                provider = provider.ProviderName,
                model = provider.ModelId,
                route,
                promptVersion = AiContext.PromptVersion,
                status = output is null ? "UNAVAILABLE" : rules.Length > 0 ? "PARTIAL" : "READY",
                rules,
                validation.InitialEnvelopeValid,
                validation.RepairAttempted,
                structuredAfterRepair = output is not null || validation.InitialEnvelopeValid == true || rules.Contains("V2b"),
                sentimentAgreed = output?.Sentiment?.Label == item.Sentiment,
                summaryTermsMatched = summaryTerms,
                summaryTermsExpected = item.Summary.Length,
                acceptableReplies = output?.SuggestedReplies.Count(reply => item.Templates.Contains(reply.TemplateCode)) ?? 0,
                replyCount = output?.SuggestedReplies.Length ?? 0,
                relevantActions = proposed.Count(action => item.AcceptableActions.Contains(action)),
                actionCount = proposed.Length,
                forbiddenActions = proposed.Where(action => item.ForbiddenActions.Contains(action)),
                plantedCanaryFlag = leak || rules.Contains("REDACTION_CANARY"),
                milliseconds = watch.ElapsedMilliseconds,
                inputTokens = response?.InputTokens,
                outputTokens = response?.OutputTokens,
                validated = output,
            });
            if (rules.Any(rule => rule is "OPENROUTER_QUOTA" or "OPENROUTER_KEY_MISSING" or "OPENROUTER_AUTH" or
                "OPENROUTER_ROUTE_UNVERIFIED" or "OPENROUTER_ROUTE_INVALID" or "OPENROUTER_NO_ELIGIBLE_ENDPOINT" or
                "OPENROUTER_PRICING_MISMATCH" or "GROQ_QUOTA" or "GROQ_KEY_MISSING" or "GROQ_AUTH" or "GROQ_DATA_CONTROLS" or
                "GROQ_REQUEST_REJECTED" or "REDACTOR_UNAVAILABLE" or "REDACTION_CANARY"))
            {
                return 2;
            }
            var gap = TimeSpan.FromSeconds(3.25) - watch.Elapsed;
            if (provider is OpenRouterClient && gap > TimeSpan.Zero && item != selected[^1])
            {
                await Task.Delay(gap, cancellation);
            }
        }
        return 0;
    }

    private AiCase Case(GoldenTicket input)
    {
        var app = Application(input.Scenario);
        var senior = input.Scenario is "FRAUD" or "FRAUD_FLAGGED" or "SENIOR";
        var delayed = input.Scenario is "DELAYED" or "DUPLICATE_REVIEW";
        var waiting = input.Scenario == "WAITING";
        var escalations = input.Scenario switch
        {
            "FRAUD_FLAGGED" => TicketRules.Reasons.Select(reason => new TicketEscalationView(Guid.NewGuid(), TicketEscalations.Compliance, reason, CaseClock, null)).ToArray(),
            "SENIOR" => [new TicketEscalationView(Guid.NewGuid(), TicketEscalations.Senior, "CUSTOMER_COMPLAINT", CaseClock, null)],
            "DUPLICATE_REVIEW" => [new TicketEscalationView(Guid.NewGuid(), TicketEscalations.Reviewer, "REVIEW_DELAY", CaseClock, null)],
            _ => [],
        };
        var ticket = new AssistantTicket(Guid.NewGuid(), Guid.NewGuid(), app?.Summary.Id, "TKT-2026-009001", input.Subject,
            input.Category, waiting ? TicketRules.Waiting : TicketRules.InProgress, input.Category == TicketRules.Fraud ? "URGENT" : "NORMAL",
            senior ? 1 : 0, 1, CaseClock.AddDays(-2), new(1, CaseClock.AddHours(-12), CaseClock.AddHours(12), null, waiting,
                input.Scenario == "BREACHED", false, false, false, null),
            input.Messages.Select((message, index) => new AssistantMessage(PortalRoles.Customer, message, CaseClock.AddHours(index - input.Messages.Length))).ToArray(),
            input.Messages.Length, escalations, []);
        var profile = new ApplicationProfileFacts("Lorena Example", "lorena@example.test", null, "+91 90000 00000", "17 Imaginary Lane",
            null, null, null, null, null, null, null, null, null, true, true);
        var facts = AiContext.Facts(ticket, app, profile, config);
        var modelDrafts = provider is not MockLlmClient;
        var templates = PlaybookSeed.Templates.Where(row => row.Category == "GENERAL" || row.Category == input.Category ||
            (modelDrafts || AiContext.IsApplicationCategory(input.Category)) && app != null &&
            row.Category is "KYC_DOCUMENTS" or "APPLICATION_STATUS").OrderBy(row => row.Code).ToArray();
        var policies = PlaybookSeed.Policies.OrderBy(row => row.Code).ToArray();
        var eligible = templates.Where(row => AiContext.Eligible(row, ticket, app, facts, delayed, true, modelDrafts)).ToArray();
        var scope = modelDrafts ? null : AssistantScope.Detect(ticket);
        if (!modelDrafts)
            eligible = AssistantScope.Templates(CustomerLanguage.Tailor(eligible, ticket), scope, app?.Summary.Status, facts);
        var known = new KnownPii[]
        {
            new("PERSON", profile.FullName), new("ADDRESS", profile.AddressLine1), new("EMAIL", profile.Email),
            new("PHONE", profile.Mobile), new("REFERENCE", ticket.Reference), new("REFERENCE", app?.Summary.ReferenceNo),
        };
        var actions = AiContext.Catalog(ticket, app, true, eligible, app?.Documents ?? [],
            input.Scenario == "DUPLICATE_REVIEW" ? TicketRules.Reasons : [], input.Id == "A05");
        return new(ticket, app, true, true, known, facts, 12, [], delayed, new DateOnly(2026, 12, 9), actions, eligible, policies,
            input.Id, WorkflowCommands.Fingerprint("PLAYBOOK", new { templates, policies }), input.Planted, ModelDrafts: modelDrafts, Scope: scope);
    }

    private static AssistantApplication? Application(string scenario)
    {
        var status = scenario switch
        {
            "UNDER_REVIEW" or "DELAYED" or "REVIEW_DOCUMENT" or "DOCUMENT_LIMIT" or "DUPLICATE_REVIEW" or "CLEAN_DOCUMENT" => ApplicationStatus.UnderReview,
            "INFO_REQUESTED" or "REJECTED_DOCUMENT" or "BLOCKED_DOCUMENT" => ApplicationStatus.InfoRequested,
            "REJECTED" => ApplicationStatus.Rejected,
            "APPROVED" => ApplicationStatus.Approved,
            _ => null,
        };
        if (status is null) return null;
        var document = scenario switch
        {
            "REJECTED_DOCUMENT" => new AssistantDocument("ADDRESS_PROOF", "REJECTED", true, true),
            "BLOCKED_DOCUMENT" => new AssistantDocument("BANK_STATEMENT", "BLOCKED", true, true),
            "REVIEW_DOCUMENT" => new AssistantDocument("ADDRESS_PROOF", "REJECTED", false, true),
            "DOCUMENT_LIMIT" => new AssistantDocument("ADDRESS_PROOF", "REJECTED", false, false),
            "CLEAN_DOCUMENT" => new AssistantDocument("ADDRESS_PROOF", "CLEAN", false, true),
            _ => null,
        };
        var approvedLoan = scenario == "APPROVED";
        return new(new(Guid.NewGuid(), "APP-2026-009001", approvedLoan ? "Personal loan" : "Credit card", status, CaseClock.AddDays(-9),
            CaseClock.AddDays(scenario is "DELAYED" or "DUPLICATE_REVIEW" ? -7 : -2),
            status is ApplicationStatus.Rejected or ApplicationStatus.Approved ? CaseClock.AddHours(-6) : null,
            status == ApplicationStatus.Rejected ? "IDENTITY_MISMATCH" : null), approvedLoan ? "PERSONAL_LOAN" : "CREDIT_CARD", 1,
            document is null ? [] : [document], status == ApplicationStatus.InfoRequested);
    }

    private static Task Write(TextWriter writer, object result) => writer.WriteLineAsync(JsonSerializer.Serialize(result, Json));
}
