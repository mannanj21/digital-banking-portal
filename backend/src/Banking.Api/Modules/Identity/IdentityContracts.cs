using FluentValidation;

namespace Banking.Api.Modules.Identity;

internal sealed record RegisterRequest(string FullName, string Email, string Password, bool Consent, string PolicyVersion);
internal sealed record LoginRequest(string Email, string Password);
internal sealed record EmailRequest(string Email);
internal sealed record TokenRequest(string Token);
internal sealed record TokenPasswordRequest(string Token, string Password);
internal sealed record CodeRequest(string Code);
internal sealed record StepUpRequest(string Password, string? Code);
internal sealed record PasswordChangeRequest(string CurrentPassword, string NewPassword);
internal sealed record StaffInviteRequest(string FullName, string Email, string Role, string Team, bool IsLead);
internal sealed record AuthenticationState(string Status, string? Role = null, string[]? RecoveryCodes = null);
internal sealed record CurrentSession(string Role, string FullName, string Email, bool MfaEnabled, bool RecentlyVerified,
    DateTimeOffset? VerificationExpiresAt);
internal sealed record MfaSetupResponse(string Secret, string AuthenticatorUri);
internal sealed record StaffSummary(Guid Id, string FullName, string Email, string Role, string Team, bool IsLead, bool IsActive,
    string Status);
internal sealed record AuditSummary(Guid Id, DateTimeOffset OccurredAt, string ActorRole, string Action, string EntityType,
    Guid? EntityId, string CorrelationId);

internal static class IdentityInput
{
    public const string PolicyVersion = "1.0";

    public static bool ValidEmail(string? email) => email is { Length: >= 7 and <= 254 }
        && email.EndsWith(".test", StringComparison.OrdinalIgnoreCase)
        && new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email)
        && !email.Any(char.IsWhiteSpace);

    public static bool PasswordBounds(string? password) => password is { Length: >= 12 and <= 128 };

    public static bool ValidName(string? name) => name is { Length: >= 2 and <= 100 }
        && name.Trim().Length >= 2 && !name.Any(char.IsControl);

    public static bool ValidToken(string? token) => token is { Length: 43 };

    public static bool ValidCode(string? code) => code is { Length: 6 } && code.All(char.IsAsciiDigit);
}

internal sealed class RegisterValidator : AbstractValidator<RegisterRequest>
{
    public RegisterValidator()
    {
        RuleFor(input => input.FullName).Must(IdentityInput.ValidName).WithMessage("Enter a fictional name of 2 to 100 characters.");
        RuleFor(input => input.Email).Must(IdentityInput.ValidEmail).WithMessage("Use an email address ending in .test.");
        RuleFor(input => input.Password).Must(IdentityInput.PasswordBounds).WithMessage("Use 12 to 128 characters.");
        RuleFor(input => input.Consent).Equal(true).WithMessage("Consent is required.");
        RuleFor(input => input.PolicyVersion).Equal(IdentityInput.PolicyVersion).WithMessage("The consent version has changed.");
    }
}

internal sealed class StaffInviteValidator : AbstractValidator<StaffInviteRequest>
{
    public StaffInviteValidator()
    {
        RuleFor(input => input.FullName).Must(IdentityInput.ValidName).WithMessage("Enter a fictional name of 2 to 100 characters.");
        RuleFor(input => input.Email).Must(IdentityInput.ValidEmail).WithMessage("Use an email address ending in .test.");
        RuleFor(input => input.Role).Must(role => role is PortalRoles.Admin or PortalRoles.Agent or PortalRoles.Reviewer)
            .WithMessage("Select a staff role.");
        RuleFor(input => input.Team).Must(team => team is { Length: >= 2 and <= 80 } && team.Trim().Length >= 2
            && !team.Any(char.IsControl)).WithMessage("Enter a team of 2 to 80 characters.");
        RuleFor(input => input.IsLead).Equal(false).When(input => input.Role != PortalRoles.Agent)
            .WithMessage("Lead access applies to support agents.");
    }
}
