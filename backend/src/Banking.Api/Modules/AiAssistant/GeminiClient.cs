using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Banking.Api.Modules.AiAssistant.LlmJson;

namespace Banking.Api.Modules.AiAssistant;

internal sealed class GeminiClient(HttpClient http, IConfiguration config, LiveProviderBudget budget) : ILlmClient
{
    public const string Model = "gemini-3.1-flash-lite";
    private const string Endpoint = "https://generativelanguage.googleapis.com/v1beta/models/" + Model + ":generateContent";
    public string ProviderName => "Gemini";
    public string ModelId => Model;

    public async Task<LlmResponse> Generate(LlmRequest request, CancellationToken cancellation)
    {
        var key = config["Gemini:ApiKey"];
        if (string.IsNullOrWhiteSpace(key))
            throw new LlmUnavailable("GEMINI_KEY_MISSING");
        if (!config.GetValue<bool>("Gemini:FreeProject"))
            throw new LlmUnavailable("GEMINI_FREE_PROJECT_REQUIRED");
        cancellation.ThrowIfCancellationRequested();
        budget.Reserve(ProviderName, request);

        using var schema = JsonDocument.Parse(request.Schema);
        using var message = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        message.Headers.Add("x-goog-api-key", key);
        message.Content = JsonContent.Create(new
        {
            systemInstruction = new { parts = new[] { new { text = request.System } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = request.User } } } },
            generationConfig = new
            {
                candidateCount = 1,
                maxOutputTokens = request.OutputBudget,
                responseMimeType = "application/json",
                responseJsonSchema = schema.RootElement,
                thinkingConfig = new { thinkingLevel = "minimal" },
            },
        });
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellation);
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.PaymentRequired)
        {
            budget.Throttle(ProviderName, response.Headers.RetryAfter);
            throw new LlmUnavailable("GEMINI_QUOTA");
        }
        if (!response.IsSuccessStatusCode)
            throw new LlmUnavailable(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "GEMINI_AUTH",
                HttpStatusCode.BadRequest or HttpStatusCode.NotFound => "GEMINI_REQUEST_REJECTED",
                _ => "GEMINI_UNAVAILABLE",
            });

        using var result = await ReadBounded(response, 160_000, "GEMINI_RESPONSE_LIMIT", cancellation);
        var root = result.RootElement;
        if (Text(root, "modelVersion") != Model || !root.TryGetProperty("candidates", out var candidates) ||
            candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() != 1)
            throw new LlmUnavailable("GEMINI_RESPONSE_INVALID");
        var candidate = candidates[0];
        if (Text(candidate, "finishReason") != "STOP" || !candidate.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.Object ||
            !content.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
            throw new LlmUnavailable("GEMINI_INCOMPLETE");
        var raw = string.Concat(parts.EnumerateArray()
            .Where(part => part.ValueKind == JsonValueKind.Object &&
                (!part.TryGetProperty("thought", out var thought) || thought.ValueKind != JsonValueKind.True))
            .Select(part => Text(part, "text")));
        if (string.IsNullOrWhiteSpace(raw)) throw new LlmUnavailable("GEMINI_RESPONSE_INVALID");
        root.TryGetProperty("usageMetadata", out var usage);
        var output = Integer(usage, "candidatesTokenCount");
        if (output is not null) output += Integer(usage, "thoughtsTokenCount") ?? 0;
        return new(ProviderName, ModelId, raw, Integer(usage, "promptTokenCount"), output);
    }
}
