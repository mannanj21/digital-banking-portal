using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Banking.Api.Modules.Notifications;
using Microsoft.Extensions.Configuration;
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

    [Fact]
    public async Task SesSendsOnlyToTheMappedAddress()
    {
        using var client = new SesFixtureClient();
        var sender = Ses(client, Map);
        await sender.SendAsync(new SecurityEmail(Alias, "Verification", "Use the portal link."), "reference", default);
        var request = Assert.Single(client.Requests);
        Assert.Equal("sender@example.test", request.FromEmailAddress);
        Assert.Equal("recipient@example.test", Assert.Single(request.Destination.ToAddresses));
        Assert.Equal("Use the portal link.", request.Content.Simple.Body.Text.Data);
        Assert.Equal("reference", Assert.Single(request.EmailTags).Value);
    }

    [Fact]
    public async Task SesRejectsUnmappedPortalAddressesBeforeDispatch()
    {
        using var client = new SesFixtureClient();
        var sender = Ses(client, "{}");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendAsync(new SecurityEmail(Alias, "Verification", "Use the portal link."), "reference", default));
        Assert.Empty(client.Requests);
    }

    private static SesEmailSender Ses(SesFixtureClient client, string mappings) =>
        new(client, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ses:From"] = "sender@example.test",
            ["Ses:Recipients"] = mappings,
        }).Build());

    private sealed class SesFixtureClient : AmazonSimpleEmailServiceV2Client
    {
        public SesFixtureClient() : base(new AnonymousAWSCredentials(), RegionEndpoint.APSouth1) { }

        public List<SendEmailRequest> Requests { get; } = [];

        public override Task<SendEmailResponse> SendEmailAsync(SendEmailRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new SendEmailResponse { HttpStatusCode = HttpStatusCode.OK, MessageId = "fixture" });
        }
    }
}
