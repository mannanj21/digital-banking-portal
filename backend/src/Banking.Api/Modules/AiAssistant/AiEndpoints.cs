using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Tickets;

namespace Banking.Api.Modules.AiAssistant;

internal static class AiEndpoints
{
    public static void AddAssistant(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<AssistantTicketSource>();
        services.AddScoped<AssistantIdentityFacts>();
        services.AddScoped<AiContext>();
        services.AddScoped<AiWorkflows>();
        services.AddScoped<AiGeneration>();
        services.AddScoped<AiValidator>();
        services.AddScoped<AssistantEvaluation>();
        services.AddScoped<AiRedactor>();
        services.AddSingleton<AiPrompts>();
        services.AddScoped<IOpenRouterBudget, OpenRouterBudget>();
        services.AddSingleton<MockLlmClient>();
        services.AddSingleton<GroqBackoff>();
        services.AddHttpClient<GroqClient>(client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddHttpClient<OpenRouterClient>(client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        switch (configuration["Assistant:Provider"] ?? "Mock")
        {
            case "Mock":
                services.AddSingleton<ILlmClient>(services => services.GetRequiredService<MockLlmClient>());
                break;
            case "OpenRouter":
            case "Hybrid":
                services.AddScoped<ILlmClient>(services => services.GetRequiredService<OpenRouterClient>());
                break;
            case "Groq":
                services.AddScoped<ILlmClient>(services => services.GetRequiredService<GroqClient>());
                break;
            default:
                throw new InvalidOperationException("Unsupported assistant provider.");
        }
        services.AddHttpClient<IPiiDetector, PresidioDetector>(client => client.Timeout = TimeSpan.FromSeconds(8)).RemoveAllLoggers();
    }

    public static void MapAssistant(this WebApplication app)
    {
        app.MapGet("/api/v1/tickets/assistant-samples", () => AiSamples.All)
            .RequireAuthorization(policy => policy.RequireRole(PortalRoles.Customer)).WithName("AssistantSampleTickets");
        var staff = app.MapGroup("/api/v1/agent").WithTags("Support assistant")
            .RequireAuthorization(policy => policy.RequireRole(PortalRoles.Agent));
        staff.MapPost("/tickets/{id:guid}/analysis", (HttpContext http, Guid id, AiWorkflows flow) => flow.Analyze(http, id))
            .WithName("AnalyzeSupportTicket").Produces<AnalysisView>();
        var scoped = staff.MapGroup("").AddEndpointFilter<IdentityMutationFilter>();
        scoped.MapGet("/tickets/{id:guid}/analysis", (HttpContext http, Guid id, AiWorkflows flow) => flow.Current(http, id))
            .WithName("GetSupportAnalysis").Produces<AnalysisView>();
        scoped.MapPost("/tickets/{id:guid}/analysis/drafts/{index:int}/prepare",
            (HttpContext http, Guid id, int index, PrepareReply input, AiWorkflows flow) => flow.Prepare(http, id, index, input))
            .WithName("PrepareSupportDraft").Produces<AssistantIntent>();
        scoped.MapPost("/analysis/{id:guid}/feedback", (HttpContext http, Guid id, FeedbackInput input, AiWorkflows flow) => flow.Feedback(http, id, input))
            .WithName("SupportAnalysisFeedback").Produces(204);
        scoped.MapPost("/tickets/{id:guid}/actions/{actionId}", (HttpContext http, Guid id, string actionId, ExecuteSuggestion input,
            AiWorkflows flow, TicketWorkflows tickets, TicketEscalations escalations) => flow.Action(http, id, actionId, input, tickets, escalations))
            .WithName("UseSupportSuggestion");
    }
}
