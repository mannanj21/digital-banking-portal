using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Banking.Api.Modules.Profiles;
using Banking.Api.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Notifications;

internal sealed class OutboxMessage
{
    public Guid Id { get; set; }
    public string EventType { get; set; } = "SECURITY_EMAIL";
    public required string Payload { get; set; }
    public string Status { get; set; } = "PENDING";
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public required string IdempotencyKey { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public Guid? LeaseId { get; set; }
}

internal interface ISecurityMail
{
    void Queue(string recipient, string subject, string body, string? portalPath = null, string? token = null,
        Guid? preferenceUserId = null, string? dedupeKey = null);
}

internal sealed record SecurityEmail(string Recipient, string Subject, string Body, Guid? PreferenceUserId = null);

internal sealed class SecurityMail(PortalDbContext db, IDataProtectionProvider keys, IConfiguration configuration,
    TimeProvider clock) : ISecurityMail
{
    internal const string ProtectionPurpose = "Banking.SecurityEmail.v1";

    public void Queue(string recipient, string subject, string body, string? portalPath = null, string? token = null,
        Guid? preferenceUserId = null, string? dedupeKey = null)
    {
        var origin = configuration["Portal:Origin"];
        if (portalPath is not null)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var portal) ||
                (portal.Scheme != Uri.UriSchemeHttps && !(portal.Scheme == Uri.UriSchemeHttp && portal.IsLoopback)))
            {
                throw new InvalidOperationException("A supported portal origin is required for security email.");
            }
            var link = new Uri(portal, portalPath);
            body += token is null ? $"\n\n{link}" : $"\n\n{link}#token={Uri.EscapeDataString(token)}";
        }

        var envelope = new SecurityEmail(recipient, subject, body, preferenceUserId);
        db.OutboxEvents.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            IdempotencyKey = dedupeKey is null ? Guid.NewGuid().ToString("N")
                : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{preferenceUserId:N}/{dedupeKey}"))),
            Payload = JsonSerializer.Serialize(keys.CreateProtector(ProtectionPurpose).Protect(JsonSerializer.Serialize(envelope))),
            CreatedAt = clock.GetUtcNow(),
            NextAttemptAt = clock.GetUtcNow(),
        });
    }

    public static void Configure(ModelBuilder model)
    {
        model.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("outbox_events");
            entity.Property(message => message.Payload).HasColumnType("jsonb");
            entity.Property(message => message.EventType).HasMaxLength(40);
            entity.Property(message => message.Status).HasMaxLength(12);
            entity.Property(message => message.LastError).HasMaxLength(80);
            entity.Property(message => message.IdempotencyKey).HasMaxLength(80);
            entity.HasIndex(message => message.IdempotencyKey).IsUnique();
            entity.HasIndex(message => new { message.Status, message.NextAttemptAt });
        });
    }
}

internal interface IEmailSender
{
    Task SendAsync(SecurityEmail email, string reference, CancellationToken cancellationToken);
}

internal sealed class SmtpEmailSender(IConfiguration configuration) : IEmailSender
{
    public async Task SendAsync(SecurityEmail email, string reference, CancellationToken cancellationToken)
    {
        var host = configuration["Smtp:Host"] ?? throw new InvalidOperationException("SMTP requires a host.");
        using var client = new SmtpClient(host, configuration.GetValue("Smtp:Port", 587))
        {
            EnableSsl = configuration.GetValue("Smtp:Tls", true),
        };
        if (configuration["Smtp:Username"] is { Length: > 0 } username)
        {
            client.Credentials = new NetworkCredential(username, configuration["Smtp:Password"]);
        }
        var recipient = DeliveryAddress(host, client.EnableSsl, email.Recipient, configuration["Smtp:Recipients"]);
        using var message = new MailMessage(configuration["Smtp:From"] ?? "security@banking.test", recipient,
            email.Subject, email.Body);
        message.Headers.Add("Message-ID", $"<{reference}@banking.test>");
        await client.SendMailAsync(message, cancellationToken);
    }

    internal static string DeliveryAddress(string host, bool tls, string portalEmail, string? mappings)
    {
        if (string.Equals(host, "mailpit", StringComparison.OrdinalIgnoreCase)) return portalEmail;
        if (!tls) throw new InvalidOperationException("External email requires TLS.");
        return VerifiedRecipient.For(portalEmail, mappings);
    }
}

internal static class VerifiedRecipient
{
    public static string For(string portalEmail, string? mappings)
    {
        var routes = JsonSerializer.Deserialize<Dictionary<string, string>>(string.IsNullOrWhiteSpace(mappings) ? "{}" : mappings);
        var destination = routes?.SingleOrDefault(pair => pair.Key.Equals(portalEmail, StringComparison.OrdinalIgnoreCase)).Value;
        if (!MailAddress.TryCreate(destination ?? "", out var mailbox) || mailbox.Address != destination ||
            routes!.Values.Count(value => string.Equals(value, destination, StringComparison.OrdinalIgnoreCase)) != 1)
            throw new InvalidOperationException("A unique verified recipient mapping is required.");
        return mailbox.Address;
    }
}

internal sealed class SecurityEmailDispatcher(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<SecurityEmailDispatcher> logger) : BackgroundService
{
    internal static (string Status, DateTimeOffset NextAttemptAt) DeliveryResult(int attempts, bool failed, DateTimeOffset now) =>
        (!failed ? "PROCESSED" : attempts >= 5 ? "DEAD" : "PENDING", now.AddSeconds(5 * (1 << Math.Min(attempts, 5))));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
                var message = await OutboxLeases.Claim(db, "SECURITY_EMAIL", clock.GetUtcNow(), stoppingToken);
                if (message is null)
                {
                    continue;
                }

                string? error = null;
                try
                {
                    var protection = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>();
                    var payload = protection.CreateProtector(SecurityMail.ProtectionPurpose)
                        .Unprotect(JsonSerializer.Deserialize<string>(message.Payload)!);
                    var email = JsonSerializer.Deserialize<SecurityEmail>(payload)!;
                    if (email.PreferenceUserId is not { } userId)
                    {
                        await Send(email, message.IdempotencyKey, scope.ServiceProvider, stoppingToken);
                    }
                    else if (await scope.ServiceProvider.GetRequiredService<IApplicationProfiles>().Get(userId, stoppingToken)
                        is { EmailUpdatesEnabled: true } profile)
                    {
                        await Send(email with { Recipient = profile.Email }, message.IdempotencyKey, scope.ServiceProvider, stoppingToken);
                    }
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    error = exception.GetType().Name;
                    logger.LogWarning("Security email delivery failed with {ErrorType}", error);
                }

                var attempts = message.Attempts + 1;
                var now = clock.GetUtcNow();
                var (status, nextAttemptAt) = DeliveryResult(attempts, error is not null, now);
                await db.OutboxEvents.Where(row => row.Id == message.Id && row.LeaseId == message.LeaseId)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.Attempts, attempts)
                        .SetProperty(row => row.Status, status).SetProperty(row => row.LastError, error)
                        .SetProperty(row => row.Payload, status == "PENDING" ? message.Payload : "{}")
                        .SetProperty(row => row.LeaseId, (Guid?)null)
                        .SetProperty(row => row.ProcessedAt, status == "PROCESSED" ? now : (DateTimeOffset?)null)
                        .SetProperty(row => row.NextAttemptAt, nextAttemptAt), stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Security outbox unavailable with {ErrorType}", exception.GetType().Name);
            }
        }
    }

    private static async Task Send(SecurityEmail email, string reference, IServiceProvider services, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        await services.GetRequiredService<IEmailSender>().SendAsync(email, reference, deadline.Token);
    }
}
