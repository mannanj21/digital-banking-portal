using System.Text.Json;
using Banking.Api.Modules.Documents;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Banking.Api.Tests;

public sealed class HostedStorageSigningTests
{
    [Fact]
    public async Task MumbaiUploadAndDownloadUseTheConfiguredHttpsOrigin()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Region"] = "ap-south-1",
            ["Storage:PublicEndpoint"] = "https://s3.ap-south-1.amazonaws.com",
            ["Storage:QuarantineBucket"] = "banking-fixture-quarantine",
            ["Storage:PrivateBucket"] = "banking-fixture-private",
            ["Storage:AccessKey"] = "fixture-access",
            ["Storage:SecretKey"] = "fixture-secret",
        }).Build();
        using var store = new S3FileStore(config);
        var expiry = DateTimeOffset.UtcNow.AddMinutes(5);
        var upload = await store.Presign("uploads/fixture.pdf", "application/pdf", 256, expiry, default);
        var target = new Uri(upload.Url);
        Assert.Equal("https://s3.ap-south-1.amazonaws.com", target.GetLeftPart(UriPartial.Authority));
        Assert.Equal("/banking-fixture-quarantine", target.AbsolutePath.TrimEnd('/'));
        Assert.Equal("uploads/fixture.pdf", upload.Fields["key"]);
        Assert.Contains("/ap-south-1/s3/aws4_request",
            upload.Fields.Single(field => field.Key.Equals("x-amz-credential", StringComparison.OrdinalIgnoreCase)).Value);
        var encoded = upload.Fields.Single(field => field.Key.Equals("policy", StringComparison.OrdinalIgnoreCase)).Value;
        using var policy = JsonDocument.Parse(Convert.FromBase64String(encoded));
        Assert.Contains(policy.RootElement.GetProperty("conditions").EnumerateArray(), condition =>
            condition.ValueKind == JsonValueKind.Array && condition.GetArrayLength() == 3 &&
            condition[0].GetString() == "content-length-range" && condition[1].GetInt32() == 256 && condition[2].GetInt32() == 256);

        var download = new Uri(await store.PresignView("documents/fixture.pdf", "application/pdf", expiry, default));
        Assert.Equal(target.GetLeftPart(UriPartial.Authority), download.GetLeftPart(UriPartial.Authority));
        Assert.Equal("/banking-fixture-private/documents/fixture.pdf", download.AbsolutePath);
        Assert.Contains("attachment; filename=", Uri.UnescapeDataString(download.Query), StringComparison.Ordinal);
    }
}
