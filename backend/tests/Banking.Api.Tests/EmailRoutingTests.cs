using Banking.Api.Modules.Notifications;
using Xunit;

namespace Banking.Api.Tests;

public class EmailRoutingTests
{
    private const string Alias = "client@portal.test";
    private const string Map = """{"client@portal.test":"recipient@example.test"}""";

    [Fact]
    public void LocalCaptureUsesThePortalAddress() =>
        Assert.Equal(Alias, SmtpEmailSender.DeliveryAddress("mailpit", false, Alias, null));

    [Fact]
    public void ExternalDeliveryUsesTheMappedMailbox() =>
        Assert.Equal("recipient@example.test", SmtpEmailSender.DeliveryAddress("smtp.example.test", true, Alias, Map));

    [Theory]
    [InlineData(false, Map)]
    [InlineData(true, "{}")]
    [InlineData(true, """{"client@portal.test":"recipient@example.test","other@portal.test":"recipient@example.test"}""")]
    public void RefusesUnprotectedMissingOrSharedExternalRoutes(bool tls, string routes) =>
        Assert.Throws<InvalidOperationException>(() => SmtpEmailSender.DeliveryAddress("smtp.example.test", tls, Alias, routes));
}
