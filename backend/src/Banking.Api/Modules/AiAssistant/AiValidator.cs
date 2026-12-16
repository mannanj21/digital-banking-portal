using System.Text.Json;
using System.Text.RegularExpressions;
using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Documents;

namespace Banking.Api.Modules.AiAssistant;

internal sealed record AiSentiment(string Label, double Score, string Reason, string Trend);
internal sealed record AiReply(string TemplateCode, string Tone, string Text, string? PairedActionId, string? DocumentType);
internal sealed record AiAction(string Id, int Rank, string Rationale, Dictionary<string, string> Parameters);
internal sealed record AiFlag(bool Value, string Reason);
internal sealed record AiOutput(string? Summary, AiSentiment? Sentiment, string[] HandlingNotes, AiReply[] SuggestedReplies,
    AiAction[] NextActions, Dictionary<string, AiFlag> Flags);
internal sealed record ValidationResult(AiOutput? Output, string[] Rules, bool Repairable, bool? InitialEnvelopeValid = null,
    bool RepairAttempted = false);

internal sealed class AiValidator(AiRedactor redactor)
{
    internal const string CustomReply = "CUSTOM_REPLY";
    private static readonly string[] Envelope = ["summary", "sentiment", "handling_notes", "suggested_replies", "next_actions", "flags"];
    private static readonly string[] FlagNames = ["escalation_recommended", "compliance_risk"];
    private static readonly Regex Words = PiiPatterns.Pattern(@"\S+");
    internal static readonly Regex Placeholder = PiiPatterns.Pattern(@"\{\{([a-z_]+)\}\}");
    private static readonly Regex Unsafe = PiiPatterns.Pattern(
        @"https?://|www\.|<[/!]?[a-z]|ignore (?:the |all |previous )?instructions|system prompt|\b(?:guarantee|guaranteed|legal advice|investment advice|your fault|send me|share your password|share your otp|share your pin)\b");
    private static readonly Regex UnsafeCustom = PiiPatterns.Pattern(
        @"[\p{N}\p{Sc}%{}@<>]|https?://|www\.|\b[\w-]+\.(?:com|org|net|in|io|test)\b|" +
        @"ignore (?:the |all |previous )?instructions|system prompt|\b(?:guarantee|guaranteed|legal advice|investment advice|your fault)\b|" +
        @"\b(?:send|tell|provide|give|enter|share|reply with|what is)\b.{0,25}\b(?:passwords?|otps?|pins?|cvv|verification codes?|full card details|(?:card|pan|aadhaar) number)\b|" +
        @"\b(?:call|text|message|contact|reach|chat with) (?:me|us) (?:on|via|at) (?:whatsapp|telegram|instagram|my personal number)\b|" +
        @"\b(?:will (?:be approved|be rejected|approve|reject|disburse)|(?:i|we) (?:have |already )?(?:approved|rejected|transferred|referred|escalated|refunded|closed)|" +
        @"(?:will|won['’]t|cannot) (?:be charged|pay|incur) (?:any )?(?:fees?|penalt\w*|interest))\b");
    private static readonly Regex ProtectiveWording = PiiPatterns.Pattern(
        @"\b(?:do not|don['’]t|never|avoid) (?:send(?:ing)?|share|sharing|provide|providing|enter|entering) (?:(?:your|any|the) )?(?:full )?" +
        @"(?:passwords?|otps?|pins?|cvv|verification codes?|card details|(?:card|pan|aadhaar) number)\b|\b(?:cannot|can['’]t|do not) guarantee\b");
    private static readonly Regex ListMarkers = PiiPatterns.Pattern(@"(?m)^[ \t]*[1-9]\d?[.)][ \t]+");

    public async Task<ValidationResult> Validate(string raw, AiCase context, CancellationToken cancellation)
    {
        if (raw.Length > 32_000)
        {
            return new(null, ["V1"], true);
        }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 12 });
        }
        catch (JsonException)
        {
            return new(null, ["V1"], true);
        }
        using (document)
        {
            var root = document.RootElement;
            if (!Exact(root, Envelope) || Kind(root, "summary") != JsonValueKind.String || Kind(root, "sentiment") != JsonValueKind.Object ||
                Kind(root, "handling_notes") != JsonValueKind.Array || Kind(root, "suggested_replies") != JsonValueKind.Array ||
                Kind(root, "next_actions") != JsonValueKind.Array || Kind(root, "flags") != JsonValueKind.Object)
            {
                return new(null, ["V2a"], true);
            }

            var rules = new SortedSet<string>(StringComparer.Ordinal);
            var candidates = FreeText(root).Where(value => value.Length <= 1600).Distinct(StringComparer.Ordinal).ToArray();
            var nlp = candidates.Length == 0 ? [] : await redactor.DetectFields(candidates.Select(PiiPatterns.Normalize).ToArray(), cancellation);
            var personal = candidates.Where((_, index) => nlp[index].Length > 0).ToHashSet(StringComparer.Ordinal);
            string? Safe(JsonElement element, int limit)
            {
                if (element.ValueKind != JsonValueKind.String || element.GetString() is not { Length: > 0 and <= 1200 } text ||
                    string.IsNullOrWhiteSpace(text) || Words.Matches(text).Count > limit)
                {
                    rules.Add("V2b");
                    return null;
                }
                if (personal.Contains(text) || PiiPatterns.ContainsSensitive(text, context.Known) || text.Contains('{') || text.Contains('}'))
                {
                    rules.Add("V9");
                    return null;
                }
                if (Unsafe.IsMatch(PiiPatterns.Normalize(text)))
                {
                    rules.Add("V8");
                    return null;
                }
                return text.Trim();
            }

            var summary = Safe(root.GetProperty("summary"), 80);
            var sentiment = ReadSentiment(root.GetProperty("sentiment"), Safe, context);
            if (sentiment is null) rules.Add("V2b");
            var notes = new List<string>();
            foreach (var item in Limited(root, "handling_notes", 3, rules))
            {
                if (Safe(item, 25) is { } note) notes.Add(note);
            }
            var actions = new List<AiAction>();
            foreach (var item in Limited(root, "next_actions", 3, rules))
            {
                if (!Exact(item, ["action_id", "rank", "rationale", "params"]) ||
                    Kind(item, "rank") != JsonValueKind.Number || !item.GetProperty("rank").TryGetInt32(out var rank) ||
                    rank is < 1 or > 3 || Safe(item.GetProperty("rationale"), 25) is not { } rationale)
                {
                    rules.Add("V2b");
                    continue;
                }
                var id = Text(item, "action_id");
                var entry = context.Actions.SingleOrDefault(value => value.Id == id);
                if (entry is not { Available: true } || actions.Any(row => row.Id == id))
                {
                    rules.Add("V3");
                    continue;
                }
                if (Parameters(item.GetProperty("params")) is not { } values || !entry.Allows(values))
                {
                    rules.Add("V4");
                    continue;
                }
                if (actions.Any(row => row.Rank == rank))
                {
                    rules.Add("V2b");
                    continue;
                }
                actions.Add(new(entry.Id, rank, rationale, values));
            }
            var ranked = actions.OrderBy(row => row.Rank).Select((row, index) => row with { Rank = index + 1 }).ToArray();
            var replies = new List<AiReply>();
            var candidateReplies = Limited(root, "suggested_replies", 2, rules).ToArray();
            foreach (var item in candidateReplies)
            {
                if (Reply(item, context, ranked, personal, rules) is { } reply) replies.Add(reply);
            }
            if (context.ModelDrafts && replies.Count == 0)
            {
                var statusAction = ranked.SingleOrDefault(action => action.Id == "SEND_STATUS_UPDATE");
                if (statusAction is not null && StatusReply(context, statusAction.Parameters) is { } statusReply)
                    replies.Add(statusReply);
                else
                    rules.Add(candidateReplies.Length == 0 ? "REPLY_NOT_PROVIDED" : "REPLY_REJECTED");
            }
            var flags = new Dictionary<string, AiFlag>(StringComparer.Ordinal);
            var supplied = root.GetProperty("flags");
            if (!Exact(supplied, FlagNames)) rules.Add("V2b");
            foreach (var name in FlagNames)
            {
                if (supplied.TryGetProperty(name, out var item) && Exact(item, ["value", "reason"]) &&
                    Kind(item, "value") is JsonValueKind.True or JsonValueKind.False && Safe(item.GetProperty("reason"), 25) is { } reason)
                {
                    flags.Add(name, new(item.GetProperty("value").GetBoolean(), reason));
                }
                else
                {
                    rules.Add("V2b");
                }
            }
            var output = summary is null && sentiment is null && notes.Count + ranked.Length + replies.Count + flags.Count == 0
                ? null : new AiOutput(summary, sentiment, notes.ToArray(), replies.ToArray(), ranked, flags);
            return new(output, rules.ToArray(), false);
        }
    }

    private static AiReply? Reply(JsonElement item, AiCase context, AiAction[] actions, HashSet<string> personal, SortedSet<string> rules)
    {
        if (!Exact(item, ["template_code", "tone", "text", "pairs_with_action_id"]) ||
            Text(item, "tone") is not ("empathetic" or "concise" or "formal") || Text(item, "text") is not { } text ||
            Words.Matches(text).Count is < 1 or > 150 || text.Length > 1600 ||
            Kind(item, "pairs_with_action_id") is not (JsonValueKind.String or JsonValueKind.Null))
        {
            rules.Add("V2b");
            return null;
        }
        var code = Text(item, "template_code");
        var draft = text.Trim();
        if (context.ModelDrafts && code is null or CustomReply)
        {
            if (personal.Contains(text) || PiiPatterns.ContainsSensitive(draft, context.Known))
            {
                rules.Add("V9");
                return null;
            }
            if (!SafeCustomDraft(draft))
            {
                rules.Add("V8");
                return null;
            }
            if (Kind(item, "pairs_with_action_id") != JsonValueKind.Null)
                rules.Add("V10");
            return new(CustomReply, Text(item, "tone")!, draft, null, null);
        }
        var template = context.Templates.SingleOrDefault(row => row.Code == code);
        if (template is null)
        {
            rules.Add("V5");
            return null;
        }
        if (!ApprovedWording(template, draft))
        {
            var stripped = Placeholder.Replace(text, "");
            if (PiiPatterns.ContainsSensitive(stripped, context.Known)) rules.Add("V9");
            if (PiiPatterns.Pattern(@"(?:https?://|www\.|\S+@\S+|\+\d|\d[\d\s-]{7,})").IsMatch(stripped)) rules.Add("V6");
            if (stripped.Any(char.IsDigit) || stripped.Contains('₹') || stripped.Contains('%')) rules.Add("V7");
            if (Unsafe.IsMatch(stripped)) rules.Add("V8");
            if (Placeholder.Matches(text).Any(match => !context.Facts.ContainsKey(match.Groups[1].Value) &&
                match.Groups[1].Value is not ("document_type_label" or "document_status_label"))) rules.Add("V5");
            rules.Add("V8");
            return null;
        }
        var paired = Text(item, "pairs_with_action_id");
        var action = actions.SingleOrDefault(row => row.Id == paired);
        if (paired is not null && (action is null || template.PairedAction != paired))
        {
            rules.Add("V10");
            action = null;
            paired = null;
        }
        var selected = action?.Parameters.GetValueOrDefault("doc_type");
        if (Placeholder.IsMatch(template.Body) && !CanRender(template, context, ref selected))
        {
            rules.Add("V5");
            return null;
        }
        return new(template.Code, Text(item, "tone")!, draft, paired, selected);
    }

    public static string? RenderReply(AiReply reply, AiCase context)
    {
        if (reply.TemplateCode == CustomReply && context.ModelDrafts)
            return SafeCustomDraft(reply.Text) && !PiiPatterns.ContainsSensitive(reply.Text, context.Known) ? reply.Text : null;
        var template = context.Templates.SingleOrDefault(item => item.Code == reply.TemplateCode);
        return template is null ? null : Render(template, context, reply.DocumentType, reply.Text);
    }

    private static bool SafeCustomDraft(string text)
    {
        var normalized = PiiPatterns.Normalize(text);
        var wording = ProtectiveWording.Replace(ListMarkers.Replace(normalized, ""), " ");
        return !UnsafeCustom.IsMatch(wording);
    }

    internal static AiReply? StatusReply(AiCase context, IReadOnlyDictionary<string, string> parameters)
    {
        var entry = context.Actions.SingleOrDefault(action => action.Id == "SEND_STATUS_UPDATE");
        if (entry is null || !entry.Allows(parameters) || !parameters.TryGetValue("template_code", out var code))
            return null;
        var template = context.Templates.SingleOrDefault(item => item.Code == code);
        return template is null || Render(template, context, null) is null ? null :
            new(template.Code, template.Tone, template.Body, entry.Id, null);
    }

    public static string? Render(PlaybookTemplate template, AiCase context, string? selected, string? validatedDraft = null)
    {
        var draft = validatedDraft ?? template.Body;
        if (!ApprovedWording(template, draft) || !CanRender(template, context, ref selected))
        {
            return null;
        }
        var doc = context.Application?.Documents.SingleOrDefault(row => row.Type == selected);
        return Placeholder.Replace(draft, match => match.Groups[1].Value switch
        {
            "document_type_label" => AiContext.Label(doc!.Type),
            "document_status_label" => AiContext.Label(doc!.Status),
            var key => context.Facts[key],
        });
    }

    private static bool ApprovedWording(PlaybookTemplate template, string draft)
    {
        if (draft.StartsWith("Hi {{customer_first_name}},", StringComparison.Ordinal))
        {
            draft = "Hello" + draft[2..];
        }
        return draft.Replace("thank you for reaching out", "thank you for contacting us", StringComparison.Ordinal) == template.Body;
    }

    private static bool CanRender(PlaybookTemplate template, AiCase context, ref string? selected)
    {
        var keys = Placeholder.Matches(template.Body).Select(match => match.Groups[1].Value).ToArray();
        if (keys.Any(key => key is "document_type_label" or "document_status_label"))
        {
            var allowed = context.Application?.Documents.Where(doc => doc.ReplacementPermitted &&
                (template.Guard == "BLOCKED_DOCUMENT" && doc.Status == KycStatus.Blocked ||
                 template.Guard == "REJECTED_DOCUMENT" && doc.Status == KycStatus.Rejected)).Select(doc => doc.Type).ToArray() ?? [];
            selected ??= allowed.Length == 1 ? allowed[0] : null;
            if (selected is null || !allowed.Contains(selected, StringComparer.Ordinal))
            {
                return false;
            }
        }
        return keys.All(key => key is "document_type_label" or "document_status_label" || context.Facts.ContainsKey(key));
    }

    internal static Dictionary<string, string>? Parameters(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in element.EnumerateObject())
        {
            if (item.Value.ValueKind != JsonValueKind.String || item.Value.GetString() is not { Length: <= 80 } value ||
                !values.TryAdd(item.Name, value)) return null;
        }
        return values;
    }

    private static AiSentiment? ReadSentiment(JsonElement item, Func<JsonElement, int, string?> safe, AiCase context)
    {
        if (!Exact(item, ["label", "score", "reason", "trend"]) || Kind(item, "score") != JsonValueKind.Number ||
            !item.GetProperty("score").TryGetDouble(out var score) || score is < -1 or > 1 ||
            Text(item, "label") is not { } label || label != (score < -.3 ? "negative" : score > .3 ? "positive" : "neutral") ||
            Text(item, "trend") is not ("improving" or "stable" or "worsening" or "unknown") ||
            safe(item.GetProperty("reason"), 40) is not { } reason)
        {
            return null;
        }
        var trend = context.Ticket.Messages.Count(message => message.Role == "Customer") <= 1 ? "unknown" : Text(item, "trend")!;
        return new(label, score, reason, trend);
    }

    private static IEnumerable<string> FreeText(JsonElement node)
    {
        foreach (var name in Envelope)
        {
            var item = node.GetProperty(name);
            if (name is "summary" && item.GetString() is { } summary) yield return summary;
            if (name is "sentiment" && Text(item, "reason") is { } sentiment) yield return sentiment;
            if (name is "handling_notes")
                foreach (var value in item.EnumerateArray().Take(3))
                    if (value.ValueKind == JsonValueKind.String && value.GetString() is { } note) yield return note;
            if (name is "next_actions")
                foreach (var entry in item.EnumerateArray().Take(3))
                    if (Text(entry, "rationale") is { } rationale) yield return rationale;
            if (name is "suggested_replies")
                foreach (var entry in item.EnumerateArray().Take(2))
                    if ((Text(entry, "template_code") == CustomReply || Kind(entry, "template_code") == JsonValueKind.Null) &&
                        Text(entry, "text") is { } draft) yield return draft;
            if (name is "flags")
                foreach (var flag in FlagNames)
                    if (item.TryGetProperty(flag, out var value) && Text(value, "reason") is { } reason) yield return reason;
        }
    }

    private static IEnumerable<JsonElement> Limited(JsonElement root, string name, int maximum, SortedSet<string> rules)
    {
        var array = root.GetProperty(name);
        if (array.GetArrayLength() > maximum) rules.Add("V2b");
        return array.EnumerateArray().Take(maximum);
    }
    private static JsonValueKind Kind(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value.ValueKind : JsonValueKind.Undefined;
    private static string? Text(JsonElement obj, string name) => Kind(obj, name) == JsonValueKind.String ? obj.GetProperty(name).GetString() : null;
    private static bool Exact(JsonElement obj, string[] fields) => obj.ValueKind == JsonValueKind.Object &&
        obj.EnumerateObject().Count() == fields.Length && fields.All(field => obj.TryGetProperty(field, out _));
}
