using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using static Banking.Api.Modules.AiAssistant.LlmJson;

namespace Banking.Api.Modules.AiAssistant;

internal sealed class GroqClient(HttpClient http, IConfiguration config, GroqBackoff backoff,
    ILogger<GroqClient> logger) : ILlmClient
{
    private const string Endpoint = "https://api.groq.com/openai/v1/chat/completions";
    public string ProviderName => "Groq";
    public string ModelId => "openai/gpt-oss-20b";

    public async Task<LlmResponse> Generate(LlmRequest request, CancellationToken cancellation)
    {
        var key = config["Groq:ApiKey"];
        if (string.IsNullOrWhiteSpace(key))
            throw new LlmUnavailable("GROQ_KEY_MISSING");
        if (!config.GetValue<bool>("Groq:ZeroDataRetention"))
            throw new LlmUnavailable("GROQ_DATA_CONTROLS");
        if (backoff.IsActive)
            throw new LlmUnavailable("GROQ_QUOTA");

        var schema = JsonNode.Parse(request.Schema)!;
        // Groq accepts the empty parameter object when it omits an empty required array.
        var parameters = schema["properties"]?["next_actions"]?["items"]?["properties"]?["params"]?["anyOf"] as JsonArray;
        foreach (var option in parameters?.OfType<JsonObject>() ?? [])
        {
            if (option["properties"] is JsonObject { Count: 0 } && option["required"] is JsonArray { Count: 0 })
                option.Remove("required");
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        message.Content = JsonContent.Create(new
        {
            model = ModelId,
            messages = new[] { new { role = "system", content = request.System }, new { role = "user", content = request.User } },
            temperature = request.Temperature,
            max_completion_tokens = request.OutputBudget,
            reasoning_effort = "low",
            stream = false,
            response_format = new { type = "json_schema", json_schema = new { name = "support_analysis", strict = true, schema } },
        });
        logger.LogInformation("Dispatching Groq support completion for model {Model}", ModelId);
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellation);
        logger.LogInformation("Groq support completion returned HTTP {StatusCode}", (int)response.StatusCode);
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.PaymentRequired)
        {
            backoff.Record(response.Headers.RetryAfter);
            throw new LlmUnavailable("GROQ_QUOTA");
        }
        if (!response.IsSuccessStatusCode)
            throw new LlmUnavailable(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "GROQ_AUTH",
                HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => "GROQ_REQUEST_REJECTED",
                _ => "GROQ_UNAVAILABLE",
            });

        using var result = await ReadBounded(response, 160_000, "GROQ_RESPONSE_LIMIT", cancellation);
        return Completion(result.RootElement, ProviderName, ModelId, "GROQ");
    }
}

internal sealed class GroqBackoff(TimeProvider clock)
{
    private readonly object sync = new();
    private DateTimeOffset until;

    public bool IsActive
    {
        get
        {
            lock (sync) return until > clock.GetUtcNow();
        }
    }

    public void Record(RetryConditionHeaderValue? retry)
    {
        lock (sync)
        {
            var now = clock.GetUtcNow();
            var next = retry?.Date ?? now + (retry?.Delta ?? TimeSpan.FromMinutes(1));
            if (next > until) until = next;
        }
    }
}
