using Banking.Api.Foundation;
using Banking.Api.Modules.Applications;
using Banking.Api.Modules.AiAssistant;
using Banking.Api.Modules.Audit;
using Banking.Api.Modules.Documents;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Notifications;
using Banking.Api.Modules.Products;
using Banking.Api.Modules.Profiles;
using Banking.Api.Modules.Tickets;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Persistence;

public sealed class PortalDbContext(DbContextOptions<PortalDbContext> options)
    : IdentityDbContext<PortalUser, IdentityRole<Guid>, Guid>(options)
{
    internal DbSet<StaffProfile> StaffProfiles => Set<StaffProfile>();
    internal DbSet<ConsentRecord> ConsentRecords => Set<ConsentRecord>();
    internal DbSet<SessionFamily> SessionFamilies => Set<SessionFamily>();
    internal DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    internal DbSet<CredentialToken> CredentialTokens => Set<CredentialToken>();
    internal DbSet<StaffInvite> StaffInvites => Set<StaffInvite>();
    internal DbSet<AuditEntry> AuditLogs => Set<AuditEntry>();
    internal DbSet<OutboxMessage> OutboxEvents => Set<OutboxMessage>();
    internal DbSet<CustomerProfile> CustomerProfiles => Set<CustomerProfile>();
    internal DbSet<Product> Products => Set<Product>();
    internal DbSet<ProductDocument> ProductRequiredDocuments => Set<ProductDocument>();
    internal DbSet<BankingApplication> Applications => Set<BankingApplication>();
    internal DbSet<ApplicationSnapshot> ApplicationSnapshots => Set<ApplicationSnapshot>();
    internal DbSet<ApplicationInfoRequest> ApplicationInfoRequests => Set<ApplicationInfoRequest>();
    internal DbSet<ApplicationTransition> ApplicationHistory => Set<ApplicationTransition>();
    internal DbSet<WorkflowCommand> WorkflowCommands => Set<WorkflowCommand>();
    internal DbSet<KycDocument> Documents => Set<KycDocument>();
    internal DbSet<PortalNotification> Notifications => Set<PortalNotification>();
    internal DbSet<SupportTicket> Tickets => Set<SupportTicket>();
    internal DbSet<TicketMessage> TicketMessages => Set<TicketMessage>();
    internal DbSet<TicketSlaCycle> TicketSlaCycles => Set<TicketSlaCycle>();
    internal DbSet<TicketTransition> TicketTransitions => Set<TicketTransition>();
    internal DbSet<TicketEscalation> TicketEscalations => Set<TicketEscalation>();
    internal DbSet<AiAnalysis> AiAnalyses => Set<AiAnalysis>();
    internal DbSet<AiFeedback> AiFeedback => Set<AiFeedback>();
    internal DbSet<OpenRouterAttempt> OpenRouterAttempts => Set<OpenRouterAttempt>();
    internal DbSet<PlaybookTemplate> PlaybookTemplates => Set<PlaybookTemplate>();
    internal DbSet<PlaybookPolicy> PlaybookPolicies => Set<PlaybookPolicy>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasSequence<long>("application_reference_number");
        modelBuilder.HasSequence<long>("ticket_reference_number");
        IdentitySchema.Configure(modelBuilder);
        AuditTrail.Configure(modelBuilder);
        SecurityMail.Configure(modelBuilder);
        ProfileSchema.Configure(modelBuilder);
        ProductSchema.Configure(modelBuilder);
        ApplicationSchema.Configure(modelBuilder);
        Foundation.WorkflowCommands.Configure(modelBuilder);
        DocumentSchema.Configure(modelBuilder);
        ApplicationNotifications.Configure(modelBuilder);
        TicketSchema.Configure(modelBuilder);
        AiSchema.Configure(modelBuilder);
    }
}
