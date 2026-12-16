using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Banking.Api.Modules.AiAssistant;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Banking.Api.Tests;

public sealed class GroqClientTests
{
    private static readonly LlmRequest Analysis = new("Respond in JSON", "Masked fixture",
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "prompts", "v2", "analysis.schema.json")),
        .2m, 2000, [], [], "TECHNICAL_ISSUE", 1);

    [Fact]
    public async Task SendsAConstrainedRequestAndParsesUsage()
    {
        using var http = new HttpClient(new Handler(async message =>
        {
            Assert.Equal("https://api.groq.com/openai/v1/chat/completions", message.RequestUri!.AbsoluteUri);
            Assert.Equal(new AuthenticationHeaderValue("Bearer", "fixture-key"), message.Headers.Authorization);
            using var json = JsonDocument.Parse(await message.Content!.ReadAsStringAsync());
            var request = json.RootElement;
            Assert.Equal("openai/gpt-oss-20b", request.GetProperty("model").GetString());
            Assert.Equal(2000, request.GetProperty("max_completion_tokens").GetInt32());
            Assert.Equal("Masked fixture", request.GetProperty("messages")[1].GetProperty("content").GetString());
            var format = request.GetProperty("response_format").GetProperty("json_schema");
            Assert.True(format.GetProperty("strict").GetBoolean());
            var emptyParams = format.GetProperty("schema").GetProperty("properties").GetProperty("next_actions")
                .GetProperty("items").GetProperty("properties").GetProperty("params").GetProperty("anyOf")[0];
            Assert.False(emptyParams.TryGetProperty("required", out _));
            Assert.False(emptyParams.GetProperty("additionalProperties").GetBoolean());
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"model":"openai/gpt-oss-20b","choices":[{"finish_reason":"stop","message":{"content":"{}"}}],"usage":{"prompt_tokens":3100,"completion_tokens":380}}"""),
            };
        }));
        var result = await Create(http).Generate(Analysis, default);
        Assert.Equal(new LlmResponse("Groq", "openai/gpt-oss-20b", "{}", 3100, 380), result);
    }

    [Fact]
    public async Task RequiresConfiguredDataControlsBeforeSendingTicketText()
    {
        using var http = new HttpClient(new Handler(_ => throw new InvalidOperationException("Unexpected dispatch.")));
        var error = await Assert.ThrowsAsync<LlmUnavailable>(() => Create(http, dataControls: false).Generate(Analysis, default));
        Assert.Equal("GROQ_DATA_CONTROLS", error.Code);
    }

    [Fact]
    public async Task RateLimitPausesSubsequentGroqRequests()
    {
        var attempts = 0;
        using var http = new HttpClient(new Handler(_ =>
        {
            attempts++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(1));
            return Task.FromResult(response);
        }));
        var client = Create(http);
        var error = await Assert.ThrowsAsync<LlmUnavailable>(() => client.Generate(Analysis, default));
        Assert.Equal("GROQ_QUOTA", error.Code);
        error = await Assert.ThrowsAsync<LlmUnavailable>(() => client.Generate(Analysis, default));
        Assert.Equal("GROQ_QUOTA", error.Code);
        Assert.Equal(1, attempts);
    }

    private static GroqClient Create(HttpClient http, bool dataControls = true)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Groq:ApiKey"] = "fixture-key",
            ["Groq:ZeroDataRetention"] = dataControls.ToString(),
        }).Build();
        return new(http, config, new LiveProviderBudget(config, TimeProvider.System), NullLogger<GroqClient>.Instance);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
