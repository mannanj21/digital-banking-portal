using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using static Banking.Api.Modules.AiAssistant.LlmJson;

namespace Banking.Api.Modules.AiAssistant;

internal sealed class LlmUnavailable(string code) : Exception(code)
{
    public string Code { get; } = code;
}

internal sealed record FreeEndpoint(string Model, string Provider, bool Structured, bool ControlsReasoning);

internal sealed class OpenRouterClient(HttpClient http, IConfiguration config, IOpenRouterBudget budget,
    ILogger<OpenRouterClient>? logger = null) : ILlmClient
{
    internal const string Origin = "https://openrouter.ai/api/v1/";
    private static readonly Regex FreeId = PiiPatterns.Pattern(@"\A[a-z0-9][a-z0-9_.-]*/[a-z0-9][a-z0-9_.-]*:free\z");
    private static readonly Regex ProviderId = PiiPatterns.Pattern(@"\A[a-z0-9][a-z0-9_.-]*(?:/[a-z0-9][a-z0-9_.-]*)?\z");
    public string ProviderName => "OpenRouter";
    public string ModelId => config["OpenRouter:ModelId"] ?? "";
    public string? RouteId => config["OpenRouter:Provider"];

    public async Task<LlmResponse> Generate(LlmRequest request, CancellationToken cancellation)
    {
        var token = config["OpenRouter:ApiKey"];
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new LlmUnavailable("OPENROUTER_KEY_MISSING");
        }
        var provider = RouteId ?? "";
        if (!FreeId.IsMatch(ModelId) || !ProviderId.IsMatch(provider) ||
            config["OpenRouter:BaseUrl"] is { } origin && origin.TrimEnd('/') + "/" != Origin)
        {
            throw new LlmUnavailable("OPENROUTER_ROUTE_INVALID");
        }
        var route = await VerifyRoute(ModelId, provider, cancellation);
        var lease = await budget.Reserve(cancellation);
        using var schema = JsonDocument.Parse(request.Schema);
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(Origin + "chat/completions"));
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        message.Content = JsonContent.Create(new
        {
            model = route.Model,
            messages = new[] { new { role = "system", content = request.System }, new { role = "user", content = request.User } },
            temperature = request.Temperature,
            max_tokens = request.OutputBudget,
            stream = false,
            reasoning = route.ControlsReasoning ? new { effort = "minimal", exclude = true } : null,
            response_format = route.Structured ? (object)new
            {
                type = "json_schema",
                json_schema = new { name = "support_analysis", strict = true, schema = schema.RootElement },
            } : new { type = "json_object" },
            provider = new
            {
                only = new[] { route.Provider },
                allow_fallbacks = false,
                require_parameters = true,
                data_collection = "deny",
                zdr = true,
                max_price = new { prompt = 0, completion = 0, request = 0 },
            },
        }, options: new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
        logger?.LogInformation("Dispatching OpenRouter support completion for model {Model} via {Route}", route.Model, route.Provider);
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellation);
        logger?.LogInformation("OpenRouter support completion returned HTTP {StatusCode}", (int)response.StatusCode);
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.PaymentRequired)
        {
            var delay = response.Headers.RetryAfter?.Delta ??
                (response.Headers.RetryAfter?.Date is { } until ? until - DateTimeOffset.UtcNow : TimeSpan.FromHours(1));
            await budget.Throttle(lease, delay, cancellation);
            throw new LlmUnavailable("OPENROUTER_QUOTA");
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new LlmUnavailable(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? "OPENROUTER_AUTH" : response.StatusCode == HttpStatusCode.BadRequest ? "OPENROUTER_REQUEST_REJECTED" :
                response.StatusCode == HttpStatusCode.NotFound ? "OPENROUTER_NO_ELIGIBLE_ENDPOINT" : "OPENROUTER_UNAVAILABLE");
        }

        using var body = await ReadBounded(response, 160_000, "OPENROUTER_RESPONSE_LIMIT", cancellation);
        var root = body.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("usage", out var usage) &&
            usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("cost", out var cost) && !Zero(cost))
        {
            await budget.Throttle(lease, TimeSpan.FromHours(24), cancellation);
            throw new LlmUnavailable("OPENROUTER_PRICING_MISMATCH");
        }
        return Completion(root, ProviderName, route.Model, "OPENROUTER");
    }

    private async Task<FreeEndpoint> VerifyRoute(string model, string provider, CancellationToken cancellation)
    {
        // OpenRouter's ZDR registry also lists Safety Retention routes for self-serve accounts.
        using var response = await http.GetAsync(Origin + "endpoints/zdr", HttpCompletionOption.ResponseHeadersRead, cancellation);
        if (!response.IsSuccessStatusCode)
        {
            throw new LlmUnavailable("OPENROUTER_ROUTE_UNVERIFIED");
        }
        using var registry = await ReadBounded(response, 3_000_000, "OPENROUTER_RESPONSE_LIMIT", cancellation);
        return VerifyRoute(registry.RootElement, model, provider) ?? throw new LlmUnavailable("OPENROUTER_ROUTE_UNVERIFIED");
    }

    private static FreeEndpoint? VerifyRoute(JsonElement root, string model, string provider)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var endpoints) ||
            endpoints.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var routes = endpoints.EnumerateArray().Where(endpoint =>
            Text(endpoint, "model_id") == model &&
            string.Equals(Text(endpoint, "tag"), provider, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (routes.Length == 0 || routes.Any(endpoint =>
            !endpoint.TryGetProperty("safety_retention", out var retention) || retention.ValueKind != JsonValueKind.False ||
            !IsFree(endpoint) || !Parameter(endpoint, "response_format") ||
            !Parameter(endpoint, "temperature") || !Parameter(endpoint, "max_tokens")))
        {
            return null;
        }
        return new(model, provider, routes.All(endpoint => Parameter(endpoint, "structured_outputs")),
            routes.All(endpoint => Parameter(endpoint, "reasoning_effort") && Parameter(endpoint, "reasoning")));
    }

    private static bool IsFree(JsonElement endpoint) => endpoint.TryGetProperty("pricing", out var prices) &&
        prices.ValueKind == JsonValueKind.Object && prices.TryGetProperty("prompt", out var prompt) && Zero(prompt) &&
        prices.TryGetProperty("completion", out var completion) && Zero(completion) &&
        prices.EnumerateObject().All(property => Zero(property.Value));

    private static bool Zero(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.TryGetDecimal(out var number) && number == 0,
        JsonValueKind.String => decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number == 0,
        _ => false,
    };

    private static bool Parameter(JsonElement endpoint, string key) => endpoint.TryGetProperty("supported_parameters", out var values) &&
        values.ValueKind == JsonValueKind.Array && values.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String && value.GetString() == key);

}
