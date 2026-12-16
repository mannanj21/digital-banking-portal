namespace Banking.Api.Modules.Tickets;

internal static class TicketRules
{
    public const string Open = "OPEN";
    public const string InProgress = "IN_PROGRESS";
    public const string Waiting = "WAITING_ON_CUSTOMER";
    public const string Resolved = "RESOLVED";
    public const string Closed = "CLOSED";
    public const string Fraud = "FRAUD_SECURITY";
    public const string Complaint = "COMPLAINT";
    public const int ActiveLimit = 5;

    public static readonly string[] ActiveStates = [Open, InProgress, Waiting];
    public static readonly string[] Categories =
        ["APPLICATION_STATUS", "KYC_DOCUMENTS", "PRODUCT_QUERY", "PROFILE_ACCOUNT", Complaint, "TECHNICAL_ISSUE", Fraud];
    public static readonly string[] Priorities = ["LOW", "NORMAL", "HIGH", "URGENT"];
    public static readonly string[] Reasons =
        ["REVIEW_DELAY", "DOCUMENT_REVIEW", "CUSTOMER_COMPLAINT", "SECURITY_CONCERN", "POLICY_CONCERN", "OTHER"];
    public static int InitialPriority(string category, bool overdue, bool repeat)
    {
        var basic = category switch { Fraud => 3, Complaint => 2, "PRODUCT_QUERY" => 0, _ => 1 };
        return Math.Min(3, basic + (overdue ? 1 : 0) + (repeat ? 1 : 0));
    }

    public static TicketSlaCycle Start(SupportTicket ticket, DateTimeOffset now)
    {
        var cycle = new TicketSlaCycle { TicketId = ticket.Id, CycleNo = ticket.ReopenedCount + 1, StartedAt = now };
        Recalculate(cycle, ticket.Priority);
        return cycle;
    }

    public static void Recalculate(TicketSlaCycle cycle, int priority)
    {
        var (first, resolution) = priority switch { 3 => (1, 8), 2 => (4, 24), 1 => (8, 48), _ => (24, 120) };
        cycle.FirstResponseDueAt = cycle.StartedAt.AddHours(first);
        cycle.ResolutionDueAt = cycle.StartedAt.AddHours(resolution) + cycle.PausedDuration;
    }

    public static DateTimeOffset ResolutionTime(TicketSlaCycle cycle, DateTimeOffset now) => cycle.PausedAt ?? now;

    public static void Resume(TicketSlaCycle cycle, DateTimeOffset now)
    {
        if (cycle.PausedAt is { } paused)
        {
            var duration = now - paused;
            cycle.PausedDuration += duration;
            cycle.ResolutionDueAt += duration;
            cycle.PausedAt = null;
        }
    }

    public static bool AtRisk(DateTimeOffset start, DateTimeOffset due, DateTimeOffset now) =>
        now >= start + (due - start) * .8 && now < due;

    public static void RecordBreaches(TicketSlaCycle cycle, DateTimeOffset now)
    {
        if (cycle.FirstRespondedAt is null && now >= cycle.FirstResponseDueAt)
        {
            cycle.FirstBreachedAt ??= cycle.FirstResponseDueAt;
        }
        if (ResolutionTime(cycle, now) >= cycle.ResolutionDueAt)
        {
            cycle.ResolutionBreachedAt ??= cycle.ResolutionDueAt;
        }
    }

    public static string? CleanText(string? value, int min, int max)
    {
        var trimmed = value?.Trim();
        return trimmed is not null && trimmed.Length >= min && trimmed.Length <= max &&
            !trimmed.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')) ? trimmed : null;
    }
}
