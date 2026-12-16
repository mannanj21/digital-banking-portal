using Banking.Api.Modules.Tickets;
using Xunit;

namespace Banking.Api.Tests;

public sealed class TicketPolicyTests
{
    [Theory]
    [InlineData("FRAUD_SECURITY", true, true, 3)]
    [InlineData("COMPLAINT", true, true, 3)]
    [InlineData("PRODUCT_QUERY", false, false, 0)]
    [InlineData("PRODUCT_QUERY", true, true, 2)]
    [InlineData("APPLICATION_STATUS", true, false, 2)]
    [InlineData("TECHNICAL_ISSUE", false, true, 2)]
    public void PriorityUsesCategoryAndCappedBoosts(string category, bool overdue, bool repeat, int expected)
        => Assert.Equal(expected, TicketRules.InitialPriority(category, overdue, repeat));

    [Theory]
    [InlineData(0, 24, 120)]
    [InlineData(1, 8, 48)]
    [InlineData(2, 4, 24)]
    [InlineData(3, 1, 8)]
    public void SlaUsesCalendarHours(int priority, int firstResponse, int resolution)
    {
        var start = DateTimeOffset.UnixEpoch.AddDays(2);
        var ticket = new SupportTicket { ReferenceNo = "TKT-DEMO", Category = "TECHNICAL_ISSUE", Subject = "Fictional ticket", Priority = priority };
        var cycle = TicketRules.Start(ticket, start);
        Assert.Equal(start.AddHours(firstResponse), cycle.FirstResponseDueAt);
        Assert.Equal(start.AddHours(resolution), cycle.ResolutionDueAt);
    }

    [Fact]
    public void PauseAndPriorityChangesPreserveCycleAndBreaches()
    {
        var start = DateTimeOffset.UnixEpoch;
        var cycle = new TicketSlaCycle { StartedAt = start };
        TicketRules.Recalculate(cycle, 1);
        TicketRules.RecordBreaches(cycle, start.AddHours(9));
        cycle.FirstRespondedAt = start.AddHours(10);
        cycle.PausedAt = start.AddHours(10);
        TicketRules.RecordBreaches(cycle, start.AddHours(70));
        Assert.Null(cycle.ResolutionBreachedAt);
        TicketRules.Resume(cycle, start.AddHours(70));
        TicketRules.Recalculate(cycle, 2);
        Assert.Equal(start.AddHours(4), cycle.FirstResponseDueAt);
        Assert.Equal(start.AddHours(84), cycle.ResolutionDueAt);
        Assert.Equal(start.AddHours(8), cycle.FirstBreachedAt);
        Assert.False(TicketRules.AtRisk(start, start.AddHours(10), start.AddHours(8).AddTicks(-1)));
        Assert.True(TicketRules.AtRisk(start, start.AddHours(10), start.AddHours(8)));
        Assert.False(TicketRules.AtRisk(start, start.AddHours(10), start.AddHours(10)));
    }
}
