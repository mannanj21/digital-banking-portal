using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace Banking.Api.Modules.Profiles;

internal sealed record ProtectedPan(string Encrypted, string Last4, string Hmac);

internal sealed class PanProtection
{
    private readonly string keyId;
    private readonly byte[] encryptionKey;
    private readonly byte[] deduplicationKey;
    private readonly IConfiguration configuration;

    public PanProtection(IConfiguration configuration)
    {
        this.configuration = configuration;
        keyId = configuration["Profiles:ActiveEncryptionKeyId"] ?? "v1";
        if (keyId.Length is < 1 or > 32 || !keyId.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            throw new InvalidOperationException("The profile encryption key ID is invalid.");
        }
        encryptionKey = ReadKey(configuration, $"Profiles:EncryptionKeys:{keyId}");
        deduplicationKey = ReadKey(configuration, "Profiles:DeduplicationKey");
        if (CryptographicOperations.FixedTimeEquals(encryptionKey, deduplicationKey))
        {
            throw new InvalidOperationException("The PAN encryption and HMAC keys must be distinct.");
        }
    }

    public string RevealSnapshot(Guid customerId, string encrypted)
    {
        var separator = encrypted.IndexOf('.');
        if (separator is < 1 or > 32)
        {
            throw new CryptographicException("Invalid protected PAN format.");
        }
        var envelope = WebEncoders.Base64UrlDecode(encrypted[(separator + 1)..]);
        if (envelope.Length != 38)
        {
            throw new CryptographicException("Invalid protected PAN length.");
        }
        var id = encrypted[..separator];
        var key = id == keyId ? encryptionKey : ReadKey(configuration, $"Profiles:EncryptionKeys:{id}");
        Span<byte> plaintext = stackalloc byte[10];
        try
        {
            using var cipher = new AesGcm(key, 16);
            cipher.Decrypt(envelope.AsSpan(0, 12), envelope.AsSpan(28), envelope.AsSpan(12, 16), plaintext,
                Encoding.UTF8.GetBytes($"banking:customer-profile:pan:{customerId:N}"));
            return Encoding.ASCII.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            if (id != keyId)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    public ProtectedPan Protect(Guid customerId, string normalizedPan)
    {
        var plaintext = Encoding.ASCII.GetBytes(normalizedPan);
        var envelope = new byte[12 + 16 + plaintext.Length];
        var nonce = envelope.AsSpan(0, 12);
        RandomNumberGenerator.Fill(nonce);
        using var cipher = new AesGcm(encryptionKey, 16);
        try
        {
            cipher.Encrypt(nonce, plaintext, envelope.AsSpan(28), envelope.AsSpan(12, 16),
                Encoding.UTF8.GetBytes($"banking:customer-profile:pan:{customerId:N}"));
            return new($"{keyId}.{WebEncoders.Base64UrlEncode(envelope)}", normalizedPan[^4..],
                Convert.ToHexString(HMACSHA256.HashData(deduplicationKey, plaintext)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static byte[] ReadKey(IConfiguration configuration, string name)
    {
        var value = configuration[name];
        if (value is null || value.Length != 64 || !value.All(Uri.IsHexDigit))
        {
            throw new InvalidOperationException("A configured 256-bit profile protection key is required.");
        }
        return Convert.FromHexString(value);
    }
}
