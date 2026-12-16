using System.Security.Cryptography;
using System.Text;
using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Products;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Documents;

internal static class KycStatus
{
    public const string Uploading = "UPLOADING";
    public const string Scanning = "SCANNING";
    public const string Clean = "CLEAN";
    public const string Blocked = "BLOCKED";
    public const string Verified = "VERIFIED";
    public const string Rejected = "REJECTED";
    public const string Superseded = "SUPERSEDED";
}

internal sealed class KycDocument
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public Guid Id { get; set; }
    public Guid ApplicationId { get; set; }
    public required string DocumentType { get; set; }
    public string Status { get; set; } = KycStatus.Uploading;
    public required string OriginalFilename { get; set; }
    public required string ContentType { get; set; }
    public long SizeBytes { get; set; }
    public required string StorageKey { get; set; }
    public string? StorageVersion { get; set; }
    public required string ExpectedSha256 { get; set; }
    public string? Sha256 { get; set; }
    public string? ScanReasonCode { get; set; }
    public string? RejectionReason { get; set; }
    public Guid? VerifiedBy { get; set; }
    public int AttemptNo { get; set; }
    public bool IsCurrent { get; set; } = true;
    public DateTimeOffset UploadExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string QuarantineKey => $"uploads/{Id:N}";
}

internal static class DocumentSchema
{
    public static void Configure(ModelBuilder model) => model.Entity<KycDocument>(entity =>
    {
        entity.ToTable("documents", table =>
        {
            table.HasCheckConstraint("CK_documents_size", "\"SizeBytes\" BETWEEN 1 AND 5242880");
            table.HasCheckConstraint("CK_documents_attempt", "\"AttemptNo\" BETWEEN 1 AND 3");
        });
        entity.Property(doc => doc.DocumentType).HasMaxLength(30);
        entity.Property(doc => doc.Status).HasMaxLength(15);
        entity.Property(doc => doc.ContentType).HasMaxLength(40);
        entity.Property(doc => doc.OriginalFilename).HasMaxLength(120);
        entity.Property(doc => doc.StorageKey).HasMaxLength(140);
        entity.Property(doc => doc.StorageVersion).HasMaxLength(1024);
        entity.Property(doc => doc.Sha256).HasMaxLength(64);
        entity.Property(doc => doc.ExpectedSha256).HasMaxLength(64);
        entity.Property(doc => doc.ScanReasonCode).HasMaxLength(30);
        entity.Property(doc => doc.RejectionReason).HasMaxLength(30);
        entity.HasIndex(doc => new { doc.ApplicationId, doc.DocumentType }).IsUnique().HasFilter("\"IsCurrent\" = TRUE");
        entity.HasIndex(doc => new { doc.ApplicationId, doc.DocumentType, doc.AttemptNo }).IsUnique();
        entity.HasIndex(doc => new { doc.Status, doc.UploadExpiresAt });
        entity.HasOne<BankingApplication>().WithMany().HasForeignKey(doc => doc.ApplicationId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Identity.PortalUser>().WithMany().HasForeignKey(doc => doc.VerifiedBy).OnDelete(DeleteBehavior.Restrict);
    });
}

internal sealed record DocumentView(Guid Id, string DocumentType, string Status, string OriginalFilename, string ContentType,
    long SizeBytes, string? ScanReasonCode, int AttemptNo, bool IsCurrent, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    string? RejectionReason);
internal sealed record InitiateUpload(Guid CommandId, string DocumentType, string SampleId, string ContentType, long SizeBytes);
internal sealed record CompleteUpload(Guid CommandId);
internal sealed record UploadPolicy(string Url, Dictionary<string, string> Fields, DateTimeOffset ExpiresAt);
internal sealed record DocumentUpload(DocumentView Document, UploadPolicy Upload);
internal sealed record StoredUpload(string Version, long Size, string ContentType);
internal sealed record DemoKycSample(string Id, string FileName, string ContentType, string? Url, long SizeBytes, string Sha256,
    string[] DocumentTypes);

internal interface IApplicationDocuments
{
    Task<bool> RequiredClean(Guid applicationId, RequiredProductDocument[] required, CancellationToken cancellationToken);
    Task<DocumentReadiness[]> Readiness(Guid applicationId, CancellationToken cancellationToken);
}

internal sealed record DocumentReadiness(string DocumentType, int AttemptNo, string Status, bool IsCurrent);

internal sealed class ApplicationDocuments(PortalDbContext db) : IApplicationDocuments
{
    public async Task<bool> RequiredClean(Guid applicationId, RequiredProductDocument[] required, CancellationToken cancellationToken)
    {
        var clean = await db.Documents.Where(row => row.ApplicationId == applicationId && row.IsCurrent &&
            (row.Status == KycStatus.Clean || row.Status == KycStatus.Verified))
            .Select(row => row.DocumentType).ToArrayAsync(cancellationToken);
        return required.Where(type => type.IsMandatory).All(type => clean.Contains(type.DocumentType, StringComparer.Ordinal));
    }

    public Task<DocumentReadiness[]> Readiness(Guid applicationId, CancellationToken cancellationToken) =>
        db.Documents.AsNoTracking().Where(row => row.ApplicationId == applicationId)
            .Select(row => new DocumentReadiness(row.DocumentType, row.AttemptNo, row.Status, row.IsCurrent)).ToArrayAsync(cancellationToken);
}

internal sealed class DemoKycSamples(IWebHostEnvironment environment, IConfiguration configuration)
{
    internal static byte[] AntivirusTestBytes() => Encoding.ASCII.GetBytes(
        "X5O!P%@AP[4\\PZX54(P^)7CC)7}$" + "EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*");

    private readonly Lazy<DemoKycSample[]> samples = new(() => ReadSamples(environment, configuration));

    public IEnumerable<DemoKycSample> Visible() => samples.Value.Where(sample => sample.Url is not null);

    public DemoKycSample? Find(string id) => samples.Value.SingleOrDefault(sample => sample.Id == id);

    private static DemoKycSample[] ReadSamples(IWebHostEnvironment environment, IConfiguration configuration)
    {
        var publicRoot = Path.Combine(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"), "demo-documents");
        var proof = new[] { "PAN_CARD", "ADDRESS_PROOF", "INCOME_PROOF", "BANK_STATEMENT" };
        var list = new List<DemoKycSample>
        {
            Read("address-original", "address-original.pdf", "application/pdf", publicRoot, ["ADDRESS_PROOF"], true),
            Read("address-replacement", "address-replacement.pdf", "application/pdf", publicRoot, ["ADDRESS_PROOF"], true),
            Read("identity-proof", "identity-proof.pdf", "application/pdf", publicRoot, ["PAN_CARD"], true),
            Read("income-proof", "income-proof.pdf", "application/pdf", publicRoot, ["INCOME_PROOF"], true),
            Read("account-statement", "account-statement.pdf", "application/pdf", publicRoot, ["BANK_STATEMENT"], true),
            Read("synthetic-proof", "fictional-proof.pdf", "application/pdf", publicRoot, proof, true),
            Read("synthetic-photo-png", "fictional-photo.png", "image/png", publicRoot, ["PHOTO"], true),
            Read("synthetic-photo-jpeg", "fictional-photo.jpg", "image/jpeg", publicRoot, ["PHOTO"], true),
        };
        if (environment.IsDevelopment() && configuration.GetValue<bool>("Storage:EnableAcceptanceSamples"))
        {
            list.Add(Read("training-unreadable", "unreadable-file.pdf", "application/pdf", publicRoot, proof, true));
            var testRoot = Path.Combine(environment.ContentRootPath, "DemoAcceptance");
            list.Add(Read("acceptance-bad-type", "wrong-type.pdf", "application/pdf", testRoot, proof, false));
            list.Add(Read("acceptance-active", "active-policy.pdf", "application/pdf", testRoot, proof, false));
            var antivirus = AntivirusTestBytes();
            list.Add(new("acceptance-antivirus", "antivirus-test.pdf", "application/pdf", null, antivirus.Length,
                Convert.ToHexString(SHA256.HashData(antivirus)), proof));
        }
        return list.ToArray();
    }

    private static DemoKycSample Read(string id, string file, string type, string root, string[] documents, bool visible)
    {
        var bytes = File.ReadAllBytes(Path.Combine(root, file));
        return new(id, file, type, visible ? $"/demo-documents/{file}" : null, bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)), documents);
    }
}
