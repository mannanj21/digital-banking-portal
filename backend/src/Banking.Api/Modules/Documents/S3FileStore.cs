using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace Banking.Api.Modules.Documents;

internal interface IFileStore
{
    Task<UploadPolicy> Presign(string key, string contentType, long size, DateTimeOffset expires, CancellationToken cancellationToken);
    Task<StoredUpload?> Inspect(string key, CancellationToken cancellationToken);
    Task<byte[]> ReadVersion(string key, string version, long expectedSize, CancellationToken cancellationToken);
    Task Promote(string key, string contentType, byte[] bytes, CancellationToken cancellationToken);
    Task<string> PresignView(string key, string contentType, DateTimeOffset expires, CancellationToken cancellationToken);
    Task RemoveQuarantineVersion(string key, string version, CancellationToken cancellationToken);
}

internal sealed class S3FileStore : IFileStore, IDisposable
{
    private readonly string quarantine;
    private readonly string clean;
    private readonly AmazonS3Client internalClient;
    private readonly AmazonS3Client publicSigner;
    private readonly Protocol publicProtocol;

    public S3FileStore(IConfiguration configuration)
    {
        quarantine = configuration["Storage:QuarantineBucket"] ?? "kyc-quarantine";
        clean = configuration["Storage:PrivateBucket"] ?? "kyc-private";
        var region = configuration["Storage:Region"] ?? "us-east-1";
        var access = configuration["Storage:AccessKey"];
        var secret = configuration["Storage:SecretKey"];
        internalClient = Client(configuration["Storage:InternalEndpoint"], region, access, secret);
        var publicEndpoint = configuration["Storage:PublicEndpoint"];
        publicSigner = Client(publicEndpoint, region, access, secret);
        publicProtocol = publicEndpoint?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true ? Protocol.HTTP : Protocol.HTTPS;
    }

    public async Task<UploadPolicy> Presign(string key, string contentType, long size, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        var request = new CreatePresignedPostRequest { BucketName = quarantine, Key = key, Expires = expires.UtcDateTime };
        request.Fields.Add("Content-Type", contentType);
        request.Conditions.Add(S3PostCondition.ExactMatch("Content-Type", contentType));
        request.Conditions.Add(S3PostCondition.ContentLengthRange(size, size));
        cancellationToken.ThrowIfCancellationRequested();
        var signed = await publicSigner.CreatePresignedPostAsync(request);
        return new(signed.Url, signed.Fields, expires);
    }

    public async Task<StoredUpload?> Inspect(string key, CancellationToken cancellationToken)
    {
        try
        {
            var response = await internalClient.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = quarantine, Key = key }, cancellationToken);
            return new(response.VersionId ?? "", response.Headers.ContentLength, response.Headers.ContentType ?? "");
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<byte[]> ReadVersion(string key, string version, long expectedSize, CancellationToken cancellationToken)
    {
        using var result = await internalClient.GetObjectAsync(new GetObjectRequest { BucketName = quarantine, Key = key, VersionId = version }, cancellationToken);
        if (result.VersionId != version || result.Headers.ContentLength != expectedSize || expectedSize is < 1 or > KycDocument.MaxBytes)
        {
            throw new InvalidDataException("The quarantined version does not match the authorized upload.");
        }
        var body = new byte[checked((int)expectedSize)];
        await result.ResponseStream.ReadExactlyAsync(body, cancellationToken);
        if (await result.ResponseStream.ReadAsync(new byte[1], cancellationToken) != 0)
        {
            throw new InvalidDataException("The quarantined version exceeded its verified size.");
        }
        return body;
    }

    public async Task Promote(string key, string contentType, byte[] bytes, CancellationToken cancellationToken)
    {
        using var data = new MemoryStream(bytes, writable: false);
        await internalClient.PutObjectAsync(new PutObjectRequest
        {
            BucketName = clean,
            Key = key,
            ContentType = contentType,
            InputStream = data,
            ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256,
        }, cancellationToken);
    }

    public async Task RemoveQuarantineVersion(string key, string version, CancellationToken cancellationToken)
    {
        await internalClient.DeleteObjectAsync(new DeleteObjectRequest { BucketName = quarantine, Key = key, VersionId = version }, cancellationToken);
    }

    public Task<string> PresignView(string key, string contentType, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var extension = contentType switch
        {
            "application/pdf" => "pdf",
            "image/png" => "png",
            "image/jpeg" => "jpg",
            _ => throw new InvalidOperationException("Unsupported reviewed document type."),
        };
        return publicSigner.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = clean,
            Key = key,
            Verb = HttpVerb.GET,
            Protocol = publicProtocol,
            Expires = expires.UtcDateTime,
            ResponseHeaderOverrides = new ResponseHeaderOverrides
            {
                ContentType = contentType,
                ContentDisposition = $"attachment; filename=\"review-document.{extension}\"",
                CacheControl = "private, no-store",
            },
        });
    }

    public void Dispose()
    {
        publicSigner.Dispose();
        internalClient.Dispose();
    }

    private static AmazonS3Client Client(string? endpoint, string region, string? access, string? secret)
    {
        var config = new AmazonS3Config { RegionEndpoint = RegionEndpoint.GetBySystemName(region) };
        if (endpoint is not null)
        {
            config.ServiceURL = endpoint;
            config.AuthenticationRegion = region;
            config.ForcePathStyle = true;
            config.RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED;
            config.ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED;
        }
        return access is not null && secret is not null
            ? new AmazonS3Client(new BasicAWSCredentials(access, secret), config) : new AmazonS3Client(config);
    }
}
