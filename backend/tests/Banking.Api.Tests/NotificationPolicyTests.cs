using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Notifications;
using Xunit;

namespace Banking.Api.Tests;

public sealed class NotificationPolicyTests
{
    [Theory]
    [InlineData("DRAFT", 24, "None")]
    [InlineData("DRAFT", 25, "DraftReminder")]
    [InlineData("DRAFT", 30, "Expire")]
    [InlineData("INFO_REQUESTED", 6, "None")]
    [InlineData("INFO_REQUESTED", 7, "InfoDay7")]
    [InlineData("INFO_REQUESTED", 14, "InfoDay14")]
    [InlineData("INFO_REQUESTED", 30, "Expire")]
    [InlineData("UNDER_REVIEW", 31, "None")]
    [InlineData("APPROVED", 31, "None")]
    public void DeadlineUsesUtcAndCurrentState(string status, int elapsedDays, string expected)
    {
        var started = DateTimeOffset.UnixEpoch.AddHours(18);
        Assert.Equal(expected, ApplicationDeadlineWorker.Due(status, started.AddDays(30), started.AddDays(elapsedDays)).ToString());
    }

    [Theory]
    [InlineData(1, true, "PENDING", 10)]
    [InlineData(2, true, "PENDING", 20)]
    [InlineData(3, true, "PENDING", 40)]
    [InlineData(4, true, "PENDING", 80)]
    [InlineData(5, true, "DEAD", 160)]
    [InlineData(5, false, "PROCESSED", 160)]
    public void EmailRetryIsBounded(int attempt, bool failed, string status, int delaySeconds)
    {
        var now = DateTimeOffset.UnixEpoch;
        Assert.Equal((status, now.AddSeconds(delaySeconds)), SecurityEmailDispatcher.DeliveryResult(attempt, failed, now));
    }
}
