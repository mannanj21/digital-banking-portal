using System.Net;
using System.Net.Mail;
using Amazon;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;

namespace Banking.Api.Modules.Notifications;

internal sealed class SesEmailSender(IAmazonSimpleEmailServiceV2 client, IConfiguration configuration) : IEmailSender
{
    public async Task SendAsync(SecurityEmail email, string reference, CancellationToken cancellationToken)
    {
        var from = configuration["Ses:From"];
        if (!MailAddress.TryCreate(from, out var sender) || sender.Address != from)
            throw new InvalidOperationException("SES requires a verified sender address.");
        var recipient = VerifiedRecipient.For(email.Recipient, configuration["Ses:Recipients"]);
        var result = await client.SendEmailAsync(new SendEmailRequest
        {
            FromEmailAddress = sender.Address,
            Destination = new Destination { ToAddresses = [recipient] },
            Content = new EmailContent
            {
                Simple = new Message
                {
                    Subject = new Content { Data = email.Subject, Charset = "UTF-8" },
                    Body = new Body { Text = new Content { Data = email.Body, Charset = "UTF-8" } },
                },
            },
            EmailTags = [new MessageTag { Name = "portal_reference", Value = reference }],
        }, cancellationToken);
        if (result.HttpStatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(result.MessageId))
            throw new InvalidOperationException("SES did not confirm delivery acceptance.");
    }

    public static void AddSender(IServiceCollection services, IConfiguration configuration)
    {
        var region = configuration["Ses:Region"];
        if (string.IsNullOrWhiteSpace(region))
            throw new InvalidOperationException("SES requires a region.");
        services.AddSingleton<IAmazonSimpleEmailServiceV2>(_ => new AmazonSimpleEmailServiceV2Client(new AmazonSimpleEmailServiceV2Config
        {
            RegionEndpoint = RegionEndpoint.GetBySystemName(region),
            MaxErrorRetry = 0,
        }));
        services.AddSingleton<IEmailSender, SesEmailSender>();
    }
}
