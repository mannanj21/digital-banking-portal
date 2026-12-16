using Banking.Api.Modules.Profiles;

namespace Banking.Api.Modules.Applications;

internal sealed record PublicRejection(string Code, string Label);

internal static class ReviewRules
{
    public static readonly PublicRejection[] Rejections =
    [
        new("DOCUMENT_VERIFICATION_FAILED", "We could not verify the required documents."),
        new("IDENTITY_MISMATCH", "The submitted information could not be verified against the provided documents."),
        new("ELIGIBILITY_NOT_MET", "The application did not meet the product's eligibility requirements."),
        new("INSUFFICIENT_INCOME", "The application did not meet the applicable income requirements."),
        new("INCOMPLETE_INFORMATION", "The information provided was insufficient to complete the review."),
        new("DUPLICATE_REQUEST", "An equivalent request already exists."),
        new("POLICY_REQUIREMENTS_NOT_MET", "The application did not meet the applicable product requirements."),
    ];

    public static PublicRejection? Rejection(string? code) => Rejections.SingleOrDefault(reason => reason.Code == code);

    public static readonly string[] ProfileFields =
    [
        "profile.fullName", "profile.email", "profile.dateOfBirth", "profile.mobile", "profile.addressLine1", "profile.addressLine2",
        "profile.city", "profile.state", "profile.pinCode", "profile.pan", "profile.aadhaarLast4", "profile.employmentType",
        "profile.annualIncomeInr",
    ];

    public static ApplicationProfileFacts ApplyProfileFields(ApplicationProfileFacts previous, ApplicationProfileFacts current, string[] requested)
    {
        var fields = requested.ToHashSet(StringComparer.Ordinal);
        return previous with
        {
            FullName = fields.Contains("profile.fullName") ? current.FullName : previous.FullName,
            Email = fields.Contains("profile.email") ? current.Email : previous.Email,
            DateOfBirth = fields.Contains("profile.dateOfBirth") ? current.DateOfBirth : previous.DateOfBirth,
            Mobile = fields.Contains("profile.mobile") ? current.Mobile : previous.Mobile,
            AddressLine1 = fields.Contains("profile.addressLine1") ? current.AddressLine1 : previous.AddressLine1,
            AddressLine2 = fields.Contains("profile.addressLine2") ? current.AddressLine2 : previous.AddressLine2,
            City = fields.Contains("profile.city") ? current.City : previous.City,
            State = fields.Contains("profile.state") ? current.State : previous.State,
            PinCode = fields.Contains("profile.pinCode") ? current.PinCode : previous.PinCode,
            PanEncrypted = fields.Contains("profile.pan") ? current.PanEncrypted : previous.PanEncrypted,
            PanLast4 = fields.Contains("profile.pan") ? current.PanLast4 : previous.PanLast4,
            AadhaarLast4 = fields.Contains("profile.aadhaarLast4") ? current.AadhaarLast4 : previous.AadhaarLast4,
            EmploymentType = fields.Contains("profile.employmentType") ? current.EmploymentType : previous.EmploymentType,
            AnnualIncomeInr = fields.Contains("profile.annualIncomeInr") ? current.AnnualIncomeInr : previous.AnnualIncomeInr,
        };
    }

    public static bool Complete(ApplicationProfileFacts profile) => profile.DateOfBirth.HasValue && profile.Mobile is not null &&
        profile.AddressLine1 is not null && profile.City is not null && profile.State is not null && profile.PinCode is not null &&
        profile.PanEncrypted is not null && profile.EmploymentType is not null && profile.AnnualIncomeInr.HasValue;
}
