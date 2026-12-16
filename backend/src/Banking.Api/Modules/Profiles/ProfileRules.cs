using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Banking.Api.Modules.Identity;
using FluentValidation;

namespace Banking.Api.Modules.Profiles;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UpdateProfileRequest(string FullName, DateOnly? DateOfBirth, string Mobile,
    string AddressLine1, string? AddressLine2, string City, string State, string PinCode,
    string? Pan, string? AadhaarLast4, string? EmploymentType,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? AnnualIncomeInr);

internal sealed record CustomerProfileResponse(string FullName, string Email, DateOnly? DateOfBirth, string? Mobile,
    string? AddressLine1, string? AddressLine2, string? City, string? State, string? PinCode, string? MaskedPan,
    string? AadhaarLast4, string? EmploymentType, string? AnnualIncomeInr, bool EmailUpdatesEnabled, bool IsComplete);

internal sealed record NotificationPreferences(bool EmailUpdatesEnabled);
internal sealed record UpdateNotificationPreferences(bool? EmailUpdatesEnabled);
internal sealed record ProfileOptions(string[] States, string[] EmploymentTypes);

internal static partial class ProfileRules
{
    internal static readonly string[] States =
    [
        "Andaman and Nicobar Islands", "Andhra Pradesh", "Arunachal Pradesh", "Assam", "Bihar", "Chandigarh",
        "Chhattisgarh", "Dadra and Nagar Haveli and Daman and Diu", "Delhi", "Goa", "Gujarat", "Haryana",
        "Himachal Pradesh", "Jammu and Kashmir", "Jharkhand", "Karnataka", "Kerala", "Ladakh", "Lakshadweep",
        "Madhya Pradesh", "Maharashtra", "Manipur", "Meghalaya", "Mizoram", "Nagaland", "Odisha", "Puducherry",
        "Punjab", "Rajasthan", "Sikkim", "Tamil Nadu", "Telangana", "Tripura", "Uttar Pradesh", "Uttarakhand", "West Bengal",
    ];

    internal static readonly string[] Employment = ["Salaried", "Self-employed", "Student", "Retired", "Unemployed", "Other"];

    public static DateOnly IndiaDate(DateTimeOffset instant) => DateOnly.FromDateTime(instant.ToOffset(TimeSpan.FromMinutes(330)).DateTime);

    public static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static string? NormalizeMobile(string? value)
    {
        if (value is null || value.Length > 20)
        {
            return null;
        }
        var normalized = value.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
        return MobilePattern().IsMatch(normalized) ? "+91" + normalized[^10..] : null;
    }

    public static string? NormalizePan(string? value) => Optional(value)?.ToUpperInvariant();
    public static bool IsPan(string? value) => value is null || PanPattern().IsMatch(value);
    public static bool IsPin(string? value) => value is { Length: 6 } && value.All(char.IsAsciiDigit);
    public static bool IsAadhaarSuffix(string? value) => value is null || value.Length == 4 && value.All(char.IsAsciiDigit);

    public static bool IsIncome(decimal? value) => value is null || value is >= 0 and <= 9999999999999999.99m &&
        decimal.Round(value.Value, 2) == value.Value;

    [GeneratedRegex(@"\A(?:\+91)?[6-9][0-9]{9}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex MobilePattern();

    [GeneratedRegex(@"\A[A-Z]{5}[0-9]{4}[A-Z]\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PanPattern();
}

internal sealed class ProfileValidator : AbstractValidator<UpdateProfileRequest>
{
    public ProfileValidator(TimeProvider clock)
    {
        RuleFor(input => input.FullName).Must(IdentityInput.ValidName).WithMessage("Enter a name of 2 to 100 characters.");
        RuleFor(input => input.DateOfBirth).Must(date => date is { } value && value <= ProfileRules.IndiaDate(clock.GetUtcNow()))
            .WithMessage("Enter a valid birth date on or before today in India.");
        RuleFor(input => input.Mobile).Must(value => ProfileRules.NormalizeMobile(value) is not null)
            .WithMessage("Enter a 10-digit Indian mobile starting with 6, 7, 8 or 9. The +91 prefix is optional.");
        RuleFor(input => input.AddressLine1).Must(value => ValidText(value, 200, optional: false)).WithMessage("Enter an address of up to 200 characters.");
        RuleFor(input => input.AddressLine2).Must(value => ValidText(value, 200, optional: true)).WithMessage("Use up to 200 characters for address line 2.");
        RuleFor(input => input.City).Must(value => ValidText(value, 100, optional: false)).WithMessage("Enter a city of up to 100 characters.");
        RuleFor(input => input.State).Must(value => ProfileRules.States.Contains(value, StringComparer.Ordinal)).WithMessage("Select a state or union territory.");
        RuleFor(input => input.PinCode).Must(ProfileRules.IsPin).WithMessage("Enter a six-digit PIN code.");
        RuleFor(input => input.Pan).Must(value => value is null or { Length: <= 20 } && ProfileRules.IsPan(ProfileRules.NormalizePan(value)))
            .WithMessage("Enter a synthetic PAN with five letters, four numbers and one letter.");
        RuleFor(input => input.AadhaarLast4).Must(value => value is null or { Length: <= 8 } && ProfileRules.IsAadhaarSuffix(ProfileRules.Optional(value)))
            .WithMessage("Enter exactly the last four digits or leave the field blank.");
        RuleFor(input => input.EmploymentType).Must(value => string.IsNullOrWhiteSpace(value) || ProfileRules.Employment.Contains(value, StringComparer.Ordinal))
            .WithMessage("Select a listed employment type.");
        RuleFor(input => input.AnnualIncomeInr).Must(ProfileRules.IsIncome).WithMessage("Enter a nonnegative amount in INR with up to two decimal places.");
    }

    private static bool ValidText(string? value, int max, bool optional) => (optional && value is null) ||
        value is { } text && text.Length <= max && (optional || !string.IsNullOrWhiteSpace(text)) && !text.Any(char.IsControl);
}
