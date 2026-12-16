using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Banking.Api.Modules.Products;
using Banking.Api.Modules.Profiles;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Banking.Api.Tests;

public sealed class CustomerProductTests
{
    [Theory]
    [InlineData("9000000000", "+919000000000")]
    [InlineData("+91 90000-00000", "+919000000000")]
    [InlineData("919000000000", null)]
    [InlineData("+915000000000", null)]
    public void IndianMobileIsNormalized(string input, string? expected)
    {
        Assert.Equal(expected, ProfileRules.NormalizeMobile(input));
    }

    [Fact]
    public void IndiaBusinessDateChangesAtIndiaMidnight()
    {
        Assert.Equal(new DateOnly(2026, 12, 8), ProfileRules.IndiaDate(new DateTimeOffset(2026, 12, 7, 18, 30, 0, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2026, 12, 7), ProfileRules.IndiaDate(new DateTimeOffset(2026, 12, 7, 18, 29, 59, TimeSpan.Zero)));
    }

    [Fact]
    public void PanEncryptionUsesFreshNoncesAndBindsCustomerWhileHmacMatchesAcrossCustomers()
    {
        var encryptionKey = RandomNumberGenerator.GetBytes(32);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Profiles:EncryptionKeys:v1"] = Convert.ToHexString(encryptionKey),
            ["Profiles:DeduplicationKey"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
        }).Build();
        var encryption = new PanProtection(config);
        var customer = Guid.NewGuid();
        var otherCustomer = Guid.NewGuid();
        const string pan = "ZZZAA4321Z";
        var first = encryption.Protect(customer, pan);
        var same = encryption.Protect(customer, pan);
        var other = encryption.Protect(otherCustomer, pan);
        Assert.Equal("321Z", first.Last4);
        Assert.Equal(first.Hmac, other.Hmac);
        Assert.NotEqual(first.Encrypted, same.Encrypted);
        Assert.StartsWith("v1.", first.Encrypted);

        var envelope = WebEncoders.Base64UrlDecode(first.Encrypted[3..]);
        var plaintext = new byte[10];
        using var cipher = new AesGcm(encryptionKey, 16);
        void Decrypt(Guid owner) => cipher.Decrypt(envelope.AsSpan(0, 12), envelope.AsSpan(28), envelope.AsSpan(12, 16), plaintext,
            Encoding.UTF8.GetBytes($"banking:customer-profile:pan:{owner:N}"));
        Decrypt(customer);
        Assert.Equal(pan, Encoding.ASCII.GetString(plaintext));
        Assert.Throws<AuthenticationTagMismatchException>(() => Decrypt(otherCustomer));
    }

    [Theory]
    [InlineData("{\"variant\":\"Premium\"}", null)]
    [InlineData("{\"variant\":\"premium\"}", "variant")]
    [InlineData("{\"variant\":\"Premium\",\"nomineeName\":\"Synthetic Nominee\"}", "nomineeRelationship")]
    [InlineData("{\"variant\":\"Premium\",\"nomineeName\":\"Synthetic Nominee\",\"nomineeRelationship\":\"Child\"}", null)]
    [InlineData("{\"variant\":\"Premium\",\"variant\":\"Standard\"}", "formData")]
    [InlineData("{\"variant\":\"Premium\",\"approved\":true}", "formData")]
    [InlineData("[]", "formData")]
    public void FormChecksRequiredChoicesConditionalFieldsAndUnknownKeys(string body, string? field)
    {
        var schema = new ProductFormSchema([
            new("variant", "Variant", "select", true, [new("Standard", "Standard"), new("Premium", "Premium")]),
            new("nomineeName", "Nominee name", "text", false, MaxLength: 100),
            new("nomineeRelationship", "Nominee relationship", "select", false, [new("Child", "Child")], RequiredWhen: "nomineeName"),
        ]);
        using var json = JsonDocument.Parse(body);
        var errors = ProductFormValidation.Validate(schema, json.RootElement);
        if (field is null)
        {
            Assert.Empty(errors);
        }
        else
        {
            Assert.True(errors.ContainsKey(field));
        }
    }
}
