using System.Net.Http.Headers;
using System.Text;

namespace Banking.Api.Modules.AiAssistant;

internal sealed class LiveProviderBudget(IConfiguration configuration, TimeProvider clock)
{
    private readonly object sync = new();
    private readonly Dictionary<string, Window> windows = new(StringComparer.Ordinal);

    public void Reserve(string provider, LlmRequest request)
    {
        var groq = provider == "Groq";
        var minuteLimit = Limit(provider, "RequestsPerMinute", groq ? 8 : 4);
        var dayLimit = Limit(provider, "RequestsPerDay", groq ? 80 : 15);
        var minuteTokens = Limit(provider, "TokensPerMinute", groq ? 7200 : 18000);
        var dayTokens = Limit(provider, "TokensPerDay", groq ? 160000 : 90000);
        var bytes = Encoding.UTF8.GetByteCount(request.System) + Encoding.UTF8.GetByteCount(request.User) +
            Encoding.UTF8.GetByteCount(request.Schema);
        // Reserve an estimate for input, plus the full configured output allowance.
        var tokens = Math.Min(minuteTokens, (bytes + 3) / 4 + request.OutputBudget);
        lock (sync)
        {
            var now = clock.GetUtcNow();
            var window = GetWindow(provider);
            while (window.Attempts.TryPeek(out var first) && first.Time <= now.AddDays(-1))
                window.Attempts.Dequeue();
            var minute = window.Attempts.Where(attempt => attempt.Time > now.AddMinutes(-1)).ToArray();
            if (window.BlockedUntil > now || minute.Length >= minuteLimit || window.Attempts.Count >= dayLimit ||
                minute.Sum(attempt => attempt.Tokens) + tokens > minuteTokens ||
                window.Attempts.Sum(attempt => attempt.Tokens) + tokens > dayTokens)
                throw new LlmUnavailable(provider.ToUpperInvariant() + "_QUOTA");
            window.Attempts.Enqueue((now, tokens));
        }
    }

    public void Throttle(string provider, RetryConditionHeaderValue? retry)
    {
        lock (sync)
        {
            var now = clock.GetUtcNow();
            var delay = retry?.Date is { } until ? until - now : retry?.Delta ?? TimeSpan.FromMinutes(1);
            var next = now.AddSeconds(Math.Clamp(delay.TotalSeconds, 1, 86400));
            var window = GetWindow(provider);
            if (next > window.BlockedUntil) window.BlockedUntil = next;
        }
    }

    private int Limit(string provider, string key, int maximum) =>
        Math.Clamp(configuration.GetValue($"{provider}:{key}", maximum), 1, maximum);

    private Window GetWindow(string provider)
    {
        if (!windows.TryGetValue(provider, out var window))
        {
            window = new Window();
            windows.Add(provider, window);
        }
        return window;
    }

    private sealed class Window
    {
        public Queue<(DateTimeOffset Time, int Tokens)> Attempts { get; } = new();
        public DateTimeOffset BlockedUntil { get; set; }
    }
}
