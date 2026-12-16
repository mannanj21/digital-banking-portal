using Banking.Api.Modules.Identity;
using Xunit;

namespace Banking.Api.Tests;

public sealed class IdentityPolicyTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1);

    [Theory]
    [InlineData("Customer", 29, true)]
    [InlineData("Customer", 30, false)]
    [InlineData("SupportAgent", 14, true)]
    [InlineData("SupportAgent", 15, false)]
    [InlineData("OpsReviewer", 15, false)]
    [InlineData("Admin", 15, false)]
    public void IdleLimitDependsOnRole(string role, int minutes, bool expected)
    {
        var session = new SessionFamily { Role = role, LastSeenAt = Now.AddMinutes(-minutes), ExpiresAt = Now.AddHours(1) };
        Assert.Equal(expected, session.IsUsable(Now));
    }

    [Fact]
    public void RecentActivityCannotExtendAnExpiredOrRevokedSession()
    {
        var session = new SessionFamily { Role = PortalRoles.Customer, LastSeenAt = Now, ExpiresAt = Now };
        Assert.False(session.IsUsable(Now));

        session.ExpiresAt = Now.AddMinutes(1);
        session.RevokedAt = Now;
        Assert.False(session.IsUsable(Now));
    }
}
