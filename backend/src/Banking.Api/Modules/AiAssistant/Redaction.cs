using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Banking.Api.Modules.AiAssistant;

internal sealed record PiiSpan(int Start, int End, string Kind);

internal interface IPiiDetector
{
    Task<PiiSpan[]> Detect(string text, CancellationToken cancellation);
}

internal sealed class PresidioDetector(HttpClient http, IConfiguration config) : IPiiDetector
{
    private sealed record Finding(int Start, int End, [property: JsonPropertyName("entity_type")] string EntityType);

    public async Task<PiiSpan[]> Detect(string text, CancellationToken cancellation)
    {
        var endpoint = config["Assistant:PresidioEndpoint"];
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException("Redaction endpoint unavailable.");
        }
        using var response = await http.PostAsJsonAsync(uri, new
        {
            text,
            language = "en",
            entities = new[] { "PERSON", "LOCATION", "EMAIL_ADDRESS", "PHONE_NUMBER", "CREDIT_CARD" },
            score_threshold = 0.4,
        }, cancellation);
        response.EnsureSuccessStatusCode();
        var findings = await response.Content.ReadFromJsonAsync<Finding[]>(cancellation)
            ?? throw new InvalidOperationException("Redaction response unavailable.");
        var offsets = new List<int> { 0 };
        foreach (var rune in text.EnumerateRunes())
        {
            offsets.Add(offsets[^1] + rune.Utf16SequenceLength);
        }
        return findings.Select(item =>
        {
            if (item.Start < 0 || item.End <= item.Start || item.End >= offsets.Count)
            {
                throw new InvalidOperationException("Invalid redaction span.");
            }
            var kind = item.EntityType switch
            {
                "PERSON" => "PERSON",
                "LOCATION" => "LOCATION",
                "PHONE_NUMBER" => "PHONE",
                "EMAIL_ADDRESS" => "EMAIL",
                "CREDIT_CARD" => "ACCOUNT",
                _ => "PII",
            };
            return new PiiSpan(offsets[item.Start], offsets[item.End], kind);
        }).ToArray();
    }
}

internal sealed record KnownPii(string Kind, string? Value);

internal static class PiiPatterns
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(150);
    public static Regex Pattern(string expression) => new(expression, Options, Timeout);
    public static readonly Regex Marker = Pattern(@"\[[A-Z][A-Z_]*_\d{1,6}\]");
    private static readonly (string Kind, Regex Pattern)[] Banking =
    [
        ("CREDENTIAL", Pattern(@"\b(?:otp|verification code|one[- ]time (?:password|code)|pin|cvv|cvc)(?:\s+(?:is|was|equals))?\s*[:=]?\s*\d(?:[ -]?\d){2,8}\b")),
        ("CREDENTIAL", Pattern(@"\b(?:password|passcode|api key)\s*(?::|=|\bis\b)\s*(?:[""'][^""'\r\n]{4,120}[""']|[^\s,;]{4,120})")),
        ("EMAIL", Pattern(@"(?<![\w.])[\w.+-]+@[\w-]+(?:\.[\w-]+)+")),
        ("UPI", Pattern(@"(?<![\w.])[\w.+-]{2,256}@[\w-]+")),
        ("PAN", Pattern(@"(?<![A-Z0-9])[A-Z]{5}[0-9]{4}[A-Z](?![A-Z0-9])")),
        ("IFSC", Pattern(@"(?<![A-Z0-9])[A-Z]{4}0[A-Z0-9]{6}(?![A-Z0-9])")),
        ("REFERENCE", Pattern(@"\b(?:TKT|APP)-\d{4}-\d+\b")),
        ("PHONE", Pattern(@"(?<!\d)(?:(?:\+?91|0)[ .-]?)?[6-9](?:[ .-]?\d){9}(?![ .-]?\d)")),
        ("AADHAAR", Pattern(@"(?<!\d)\d(?:[ .-]?\d){11}(?![ .-]?\d)")),
        ("ACCOUNT", Pattern(@"(?<!\d)\d(?:[ .-]?\d){8,}(?!\d)")),
        ("POSTCODE", Pattern(@"(?<!\d)[1-9]\d{5}(?!\d)")),
    ];
    public static readonly Regex LongDigits = Pattern(@"\p{Nd}{9,}");

    public static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.Normalize(NormalizationForm.FormKC).EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category == UnicodeCategory.Format)
            {
                continue;
            }
            if (category == UnicodeCategory.DecimalDigitNumber)
            {
                builder.Append((char)('0' + (int)Rune.GetNumericValue(rune)));
            }
            else if (category == UnicodeCategory.DashPunctuation)
            {
                builder.Append('-');
            }
            else if (category == UnicodeCategory.SpaceSeparator)
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(rune.ToString());
            }
        }
        return builder.ToString();
    }

    public static IEnumerable<(string Kind, Regex Pattern)> Known(IEnumerable<KnownPii> values)
        => values.Where(value => value.Value is { Length: >= 3 })
            .OrderByDescending(value => value.Value!.Length)
            .Select(value => (value.Kind, Pattern($@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(Normalize(value.Value!))}(?![\p{{L}}\p{{N}}])")));

    public static IEnumerable<(string Kind, Regex Pattern)> Rules => Banking;

    public static bool ContainsSensitive(string text, IEnumerable<KnownPii> known)
    {
        var normalized = Normalize(text);
        return Marker.IsMatch(normalized) || LongDigits.IsMatch(normalized) ||
            Known(known).Concat(Banking).Any(item => item.Pattern.IsMatch(normalized));
    }
}

internal sealed class AiRedactor(IPiiDetector detector)
{
    internal const int Version = 3;

    public async Task<string[]> Redact(string[] fields, KnownPii[] known, CancellationToken cancellation)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Token(string kind, string raw)
        {
            var key = kind + "\n" + raw.Trim();
            if (!tokens.TryGetValue(key, out var token))
            {
                var number = numbers.GetValueOrDefault(kind) + 1;
                numbers[kind] = number;
                token = $"[{kind}_{number}]";
                tokens.Add(key, token);
            }
            return token;
        }

        var rules = PiiPatterns.Known(known).Concat(PiiPatterns.Rules)
            .Prepend(("PII", PiiPatterns.Marker)).ToArray();
        var cleaned = fields.Select(field =>
        {
            var value = PiiPatterns.Normalize(field);
            var spans = rules.SelectMany(rule => rule.Item2.Matches(value)
                .Select(match => new PiiSpan(match.Index, match.Index + match.Length, rule.Item1)));
            var output = new StringBuilder(value.Length);
            var end = 0;
            foreach (var span in MergeOverlaps(spans))
            {
                output.Append(value.AsSpan(end, span.Start - end));
                output.Append(Token(span.Kind, value[span.Start..span.End]));
                end = span.End;
            }
            output.Append(value.AsSpan(end));
            return output.ToString();
        }).ToArray();
        var findings = await DetectFields(cleaned, cancellation);
        for (var field = 0; field < cleaned.Length; field++)
        {
            var value = cleaned[field];
            var protectedSpans = PiiPatterns.Marker.Matches(value);
            var end = value.Length;
            foreach (var span in findings[field].OrderByDescending(span => span.Start).ThenByDescending(span => span.End))
            {
                if (span.End > end || protectedSpans.Any(marker => span.Start < marker.Index + marker.Length && span.End > marker.Index))
                {
                    continue;
                }
                value = value[..span.Start] + Token(span.Kind, value[span.Start..span.End]) + value[span.End..];
                end = span.Start;
            }
            cleaned[field] = PiiPatterns.LongDigits.Replace(value, match => Token("ACCOUNT", match.Value));
        }
        return cleaned;
    }

    private static IEnumerable<PiiSpan> MergeOverlaps(IEnumerable<PiiSpan> spans)
    {
        PiiSpan? current = null;
        foreach (var span in spans.OrderBy(span => span.Start).ThenByDescending(span => span.End))
        {
            if (current is null || span.Start >= current.End)
            {
                if (current is not null) yield return current;
                current = span;
            }
            else if (span.End > current.End)
            {
                current = current with { End = span.End };
            }
        }
        if (current is not null) yield return current;
    }

    public async Task<PiiSpan[][]> DetectFields(string[] fields, CancellationToken cancellation)
    {
        const string boundary = "\n\n";
        var spans = await detector.Detect(string.Join(boundary, fields), cancellation);
        var output = new PiiSpan[fields.Length][];
        var offset = 0;
        for (var index = 0; index < fields.Length; index++)
        {
            var start = offset;
            var end = start + fields[index].Length;
            output[index] = spans.Where(span => span.Start < end && span.End > start)
                .Select(span => span with { Start = Math.Max(0, span.Start - start), End = Math.Min(end, span.End) - start }).ToArray();
            offset = end + boundary.Length;
        }
        return output;
    }
}
