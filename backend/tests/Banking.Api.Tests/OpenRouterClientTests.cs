using System.Net;
using System.Text;
using System.Text.Json;
using Banking.Api.Modules.AiAssistant;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Banking.Api.Tests;

public sealed class OpenRouterClientTests
{
    private const string Model = "test/synthetic-model:free";
    private const string Provider = "test-provider/global";
    private const string FixtureKey = "synthetic-evaluation-key";
    private static readonly LlmRequest Analysis = new("Synthetic support prompt", "Redacted support data",
        """{"type":"object","properties":{}}""", .2m, 2000, [], [], "PRODUCT_QUERY", 1);

    [Fact]
    public async Task PinnedZeroPriceRouteSendsNoToolsOrFallback()
    {
        var budget = new StubBudget();
        using var http = new HttpClient(new StubHttp(async request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("https://openrouter.ai/api/v1/endpoints/zdr", request.RequestUri!.AbsoluteUri);
                Assert.Null(request.Headers.Authorization);
                return Response(HttpStatusCode.OK, Metadata());
            }
            Assert.Equal("https://openrouter.ai/api/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            Assert.Equal(FixtureKey, request.Headers.Authorization?.Parameter);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var input = body.RootElement;
            Assert.Equal(Model, input.GetProperty("model").GetString());
            Assert.False(input.TryGetProperty("models", out _));
            Assert.False(input.TryGetProperty("tools", out _));
            var routing = input.GetProperty("provider");
            Assert.False(routing.GetProperty("allow_fallbacks").GetBoolean());
            Assert.True(routing.GetProperty("require_parameters").GetBoolean());
            Assert.True(routing.GetProperty("zdr").GetBoolean());
            Assert.Equal("deny", routing.GetProperty("data_collection").GetString());
            Assert.Equal(Provider, routing.GetProperty("only")[0].GetString());
            Assert.All(routing.GetProperty("max_price").EnumerateObject(), value => Assert.Equal(0, value.Value.GetInt32()));
            Assert.Equal("json_schema", input.GetProperty("response_format").GetProperty("type").GetString());
            return Response(HttpStatusCode.OK, Completion("0"));
        }));
        var adapter = new OpenRouterClient(http, Config(), budget);
        var result = await adapter.Generate(Analysis, default);
        Assert.Equal(Model, result.Model);
        Assert.Equal(1, budget.Attempts);
        Assert.Equal(11, result.InputTokens);
    }

    [Theory]
    [InlineData("""{"data":[]}""")]
    [InlineData("""{"data":[{"model_id":"test/synthetic-model","tag":"test-provider/global","safety_retention":false,"pricing":{"prompt":"0","completion":"0"},"supported_parameters":["max_tokens","temperature","response_format"]}]}""")]
    [InlineData("""{"data":[{"model_id":"test/synthetic-model:free","tag":"other-provider/global","safety_retention":false,"pricing":{"prompt":"0","completion":"0"},"supported_parameters":["max_tokens","temperature","response_format"]}]}""")]
    public Task RouteOutsideStrictRetentionRegistryNeverReceivesPrompt(string registry) => AssertUnverifiedRoute(registry);

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("\"false\"")]
    public Task StrictRetentionRequiresExplicitFalse(string? retention) =>
        AssertUnverifiedRoute(Metadata().Replace("\"safety_retention\":false,",
            retention is null ? "" : "\"safety_retention\":" + retention + ",", StringComparison.Ordinal));

    [Theory]
    [InlineData("0.000001", "max_tokens,temperature,response_format,structured_outputs")]
    [InlineData("0", "max_tokens,temperature")]
    public async Task ProviderWithChangingPriceOrMissingJsonSupportNeverReceivesPrompt(string price, string parameters)
    {
        var budget = new StubBudget();
        using var http = new HttpClient(new StubHttp(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            return Response(HttpStatusCode.OK, Metadata(price, parameters));
        }));
        var error = await Assert.ThrowsAsync<LlmUnavailable>(() => new OpenRouterClient(http, Config(), budget).Generate(Analysis, default));
        Assert.Equal("OPENROUTER_ROUTE_UNVERIFIED", error.Code);
        Assert.Equal(0, budget.Attempts);
    }

    [Theory]
    [InlineData("test/synthetic-model", null, "OPENROUTER_ROUTE_INVALID")]
    [InlineData("openrouter/free", null, "OPENROUTER_ROUTE_INVALID")]
    [InlineData(Model, "https://unapproved.test", "OPENROUTER_ROUTE_INVALID")]
    public async Task UnapprovedModelOrOriginFailsBeforeNetwork(string model, string? origin, string code)
    {
        var budget = new StubBudget();
        using var http = new HttpClient(new StubHttp(_ => Task.FromException<HttpResponseMessage>(
            new InvalidOperationException("Expected no HTTP call."))));
        var error = await Assert.ThrowsAsync<LlmUnavailable>(() => new OpenRouterClient(http, Config(model, origin), budget).Generate(Analysis, default));
        Assert.Equal(code, error.Code);
        Assert.Equal(0, budget.Attempts);
    }

    [Theory]
    [InlineData(429, "0", "OPENROUTER_QUOTA")]
    [InlineData(402, "0", "OPENROUTER_QUOTA")]
    [InlineData(200, "0.02", "OPENROUTER_PRICING_MISMATCH")]
    public async Task SuspensionDoesNotRetryProviderErrorsOrUnexpectedCost(int status, string cost, string code)
    {
        var budget = new StubBudget();
        using var http = new HttpClient(new StubHttp(request => request.Method == HttpMethod.Get ?
            Response(HttpStatusCode.OK, Metadata()) : Response((HttpStatusCode)status, Completion(cost))));
        var error = await Assert.ThrowsAsync<LlmUnavailable>(() => new OpenRouterClient(http, Config(), budget).Generate(Analysis, default));
        Assert.Equal(code, error.Code);
        Assert.Equal(1, budget.Attempts);
        Assert.True(budget.Throttled);
    }

    private static async Task AssertUnverifiedRoute(string registry)
    {
        var budget = new StubBudget();
        using var http = new HttpClient(new StubHttp(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Headers.Authorization);
            return Response(HttpStatusCode.OK, registry);
        }));
        var error = await Assert.ThrowsAsync<LlmUnavailable>(() => new OpenRouterClient(http, Config(), budget).Generate(Analysis, default));
        Assert.Equal("OPENROUTER_ROUTE_UNVERIFIED", error.Code);
        Assert.Equal(0, budget.Attempts);
    }

    private static IConfiguration Config(string model = Model, string? origin = null) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenRouter:ModelId"] = model,
            ["OpenRouter:Provider"] = Provider,
            ["OpenRouter:ApiKey"] = FixtureKey,
            ["OpenRouter:BaseUrl"] = origin
        }).Build();

    private static HttpResponseMessage Response(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Metadata(string price = "0", string parameters = "max_tokens,temperature,response_format,structured_outputs") =>
        JsonSerializer.Serialize(new
        {
            data = new[]
            {
                new
                {
                    model_id = Model,
                    tag = Provider,
                    safety_retention = false,
                    pricing = new { prompt = price, completion = "0" },
                    supported_parameters = parameters.Split(','),
                },
            }
        });

    private static string Completion(string cost) => JsonSerializer.Serialize(new
    {
        model = Model,
        choices = new[] { new { finish_reason = "stop", message = new { content = "{}" } } },
        usage = new { cost, prompt_tokens = 11, completion_tokens = 7 },
    });

    private sealed class StubHttp(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public StubHttp(Func<HttpRequestMessage, HttpResponseMessage> answer)
            : this(request => Task.FromResult(answer(request)))
        {
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(request);
    }

    private sealed class StubBudget : IOpenRouterBudget
    {
        public int Attempts { get; private set; }
        public bool Throttled { get; private set; }
        public Task<Guid> Reserve(CancellationToken cancellation)
        {
            Attempts++;
            return Task.FromResult(Guid.NewGuid());
        }
        public Task Throttle(Guid attempt, TimeSpan retryAfter, CancellationToken cancellation)
        {
            Throttled = true;
            return Task.CompletedTask;
        }
    }
}
