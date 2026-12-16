using System.Text.Json;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Tickets;

namespace Banking.Api.Modules.AiAssistant;

internal sealed record TranscriptTurn(string Role, int HoursAgo, string Text);
internal sealed record AssistantTranscript(TranscriptTurn[] Messages, int OlderMessagesOmitted, TranscriptTurn[] EarlierContext)
{
    // Use UTF-8 bytes as a conservative, tokenizer-independent input bound.
    private const int RecentBudget = 12_000;
    private const int LatestTurnBudget = 4_000;
    private const int EarlierExcerptLength = 360;

    public static AssistantTranscript Build(AssistantTicket ticket, string[] redacted, DateTimeOffset now)
    {
        TranscriptTurn Turn(AssistantMessage row, string text) => new(row.Role == PortalRoles.Customer ? "customer" : "support",
            (int)Math.Max(0, (now - row.At).TotalHours), text);
        var recent = ticket.Messages.Zip(redacted.Skip(1), Turn).ToArray();
        var selected = new List<TranscriptTurn>();
        var omitted = new List<TranscriptTurn>();
        var remaining = RecentBudget;
        var latestCustomer = Array.FindLastIndex(recent, row => row.Role == "customer");
        for (var index = recent.Length - 1; index >= 0; index--)
        {
            var row = recent[index];
            var reserve = latestCustomer >= 0 && index > latestCustomer ? LatestTurnBudget + 100 : 0;
            var size = JsonSerializer.SerializeToUtf8Bytes(row.Text).Length + 100;
            if (size <= remaining - reserve)
            {
                selected.Add(row);
                remaining -= size;
            }
            else if (index == latestCustomer)
            {
                selected.Add(row with { Text = Excerpt(row.Text, 620) });
                remaining -= LatestTurnBudget + 100;
            }
            else
                omitted.Add(row);
        }
        selected.Reverse();
        var earlier = new List<TranscriptTurn>();
        if (ticket.OpeningMessage is { } opening)
            earlier.Add(Turn(opening, Excerpt(redacted[^1], EarlierExcerptLength)));
        foreach (var row in omitted.Take(3).Reverse())
            earlier.Add(row with { Text = Excerpt(row.Text, EarlierExcerptLength) });
        return new(selected.ToArray(), ticket.MessageCount - selected.Count, earlier.ToArray());
    }

    private static string Excerpt(string text, int limit)
    {
        if (text.Length <= limit) return text;
        var half = limit / 2;
        var left = char.IsHighSurrogate(text[half - 1]) ? half - 1 : half;
        var right = char.IsLowSurrogate(text[^half]) ? half - 1 : half;
        return text[..left] + " … " + text[^right..];
    }
}
