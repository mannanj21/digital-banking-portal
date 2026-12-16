using System.Text.Json;

namespace Banking.Api.Modules.AiAssistant;

internal static class LlmJson
{
    public static LlmResponse Completion(JsonElement root, string provider, string model, string errorPrefix)
    {
        if (Text(root, "model") != model || !root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() != 1)
        {
            throw new LlmUnavailable(errorPrefix + "_RESPONSE_INVALID");
        }

        var choice = choices[0];
        var finish = Text(choice, "finish_reason");
        if (finish != "stop" || !choice.TryGetProperty("message", out var reply) || Text(reply, "content") is not { Length: > 0 } raw)
        {
            throw new LlmUnavailable(errorPrefix + (finish switch
            {
                "length" => "_OUTPUT_TRUNCATED",
                "content_filter" => "_FILTERED",
                _ => "_INCOMPLETE",
            }));
        }

        root.TryGetProperty("usage", out var usage);
        return new(provider, model, raw, Integer(usage, "prompt_tokens"), Integer(usage, "completion_tokens"));
    }

    internal static string? Text(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    internal static int? Integer(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var number) && number >= 0 ? number : null;

    internal static async Task<JsonDocument> ReadBounded(HttpResponseMessage response, int max, string errorCode, CancellationToken cancellation)
    {
        if (response.Content.Headers.ContentLength > max)
            throw new LlmUnavailable(errorCode);

        await using var source = await response.Content.ReadAsStreamAsync(cancellation);
        using var buffer = new MemoryStream();
        var block = new byte[8192];
        int length;
        while ((length = await source.ReadAsync(block, cancellation)) != 0)
        {
            if (buffer.Length + length > max)
                throw new LlmUnavailable(errorCode);
            buffer.Write(block, 0, length);
        }
        buffer.Position = 0;
        return await JsonDocument.ParseAsync(buffer, new JsonDocumentOptions { MaxDepth = 24 }, cancellation);
    }
}
