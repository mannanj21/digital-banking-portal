using Banking.Api.Modules.Applications;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Tickets;

namespace Banking.Api.Modules.AiAssistant;

internal static class AssistantScope
{
    internal const string Terms = "PRODUCT_TERMS";
    internal const string LateRepayment = "LATE_REPAYMENT";
    internal const string PersonalContact = "PERSONAL_CONTACT";
    internal const string Other = "OUTSIDE_PORTAL";
    private static readonly System.Text.RegularExpressions.Regex StaffContact = PiiPatterns.Pattern(
        @"\b(?:(?:tell|give|send) me|share(?: with me)?|(?:can|could|may) i (?:have|get)|(?:what is|what['’]s)) your " +
        @"(?:(?:personal |private )?(?:mobile|cell|phone|whatsapp) (?:number|no)|(?:personal |private )?(?:number|whatsapp|instagram|telegram)|" +
        @"(?:personal |private )(?:e-?mail(?: address)?|contact (?:details|info))|social media (?:account|handle))\b" +
        @"(?!\s+(?:for|of)\s+(?:the\s+)?(?:bank|customer support|support|helpline)\b)");
    private static readonly System.Text.RegularExpressions.Regex OffPortal = PiiPatterns.Pattern(
        @"\b(?:(?:can|could|may) (?:i|we) (?:call|text|message|dm) you (?:privately|personally|(?:on|via) (?:whatsapp|instagram|telegram))|" +
        @"(?:chat|talk|connect) (?:with you |together )?(?:privately|off(?: the)? portal|(?:on|via) (?:whatsapp|instagram|telegram)))\b");
    private static readonly System.Text.RegularExpressions.Regex LatePayment = PiiPatterns.Pattern(
        @"\b(?:late (?:payment|fee|charge|penalt\w*|in (?:returning|paying))|miss\w* (?:a |my |an )?(?:payment|instal\w*|emi)|grace period|(?:pay\w*|repay\w*) .{0,20}\blate)\b");
    private static readonly System.Text.RegularExpressions.Regex ProductTerms = PiiPatterns.Pattern(
        @"\b(?:repay\w*|late (?:payment|fee|charge|penalt\w*|in (?:returning|paying))|miss\w* (?:a |my |an )?(?:payment|instal\w*|emi)|returning the loan|grace period|interest rate|prepayment|foreclos\w*|terms (?:and|&) conditions|annual fee|credit score|disburs\w*|loan agreement)\b");
    private static readonly System.Text.RegularExpressions.Regex Catalog = PiiPatterns.Pattern(
        @"\b(?:catalog\w*|eligib\w*|requirements?|documents?|products|savings accounts?|fixed deposits?)\b");
    private static readonly System.Text.RegularExpressions.Regex Unrelated = PiiPatterns.Pattern(
        @"\b(?:weather forecast|write (?:me )?(?:a poem|an essay|code)|stock (?:tip|pick|recommendation)|who (?:will win|won) the match)\b");

    internal static string? Detect(AssistantTicket ticket)
    {
        var messages = ticket.Messages.Where(m => m.Role == PortalRoles.Customer).Select(m => m.Text).ToArray();
        var language = CustomerLanguage.From(messages, ticket.Subject);
        if (language.Security || language.ThirdParty || language.PaymentDispute)
            return null;
        var latest = messages.LastOrDefault() ?? "";
        if (StaffContact.IsMatch(latest) || OffPortal.IsMatch(latest)) return PersonalContact;
        if (ticket.Category == TicketRules.Fraud) return null;
        if (LatePayment.IsMatch(latest)) return LateRepayment;
        if (ProductTerms.IsMatch(latest)) return Terms;
        if (Unrelated.IsMatch(latest) || ticket.Category == "PRODUCT_QUERY" &&
            !Catalog.IsMatch(latest) && !language.Acknowledgement && !language.Supervisor)
            return Other;
        return null;
    }

    internal static PlaybookTemplate[] Templates(PlaybookTemplate[] existing, string? scope, string? status,
        IReadOnlyDictionary<string, string> facts)
    {
        if (scope is null) return existing;
        var opening = facts.ContainsKey("customer_first_name") ? "Hello {{customer_first_name}}, " : "Hello, ";
        if (scope == PersonalContact)
            return [new("S-CONTACT", "GENERAL", "concise",
                opening + "I can help you here in the support portal. I cannot share personal contact details or continue the conversation outside this ticket. If you still need help with your application, please reply here.",
                PersonalContact, null, "v8")];
        var approval = status == ApplicationStatus.Approved ? "Your {{product_name}} application shows as approved. " : "";
        var productTerms = scope is Terms or LateRepayment;
        var body = productTerms
            ? opening + "thank you for contacting us. " + approval +
              (scope == LateRepayment
                  ? "For late repayment, please check the terms and conditions in your loan agreement. The application portal cannot confirm what would happen if a payment is late. "
                  : "Please check the terms and conditions in your product agreement for the rules that apply. The portal cannot confirm individual product terms. ") +
              "If you need help finding the relevant section, let us know. Please keep account details out of this ticket."
            : opening + "thank you for contacting us. I can help with using the portal, your applications and documents. For product terms, please refer to the product agreement. If you have a portal question, tell us which step you need help with.";
        return [new(productTerms ? "S-TERMS" : "S-SCOPE", "GENERAL", "concise", body, scope, null, "v7")];
    }

    internal static ValidationResult Apply(ValidationResult result, AiCase data)
    {
        if (data.Scope is null || result.Output is not { } output) return result;
        var template = data.Templates.Single();
        var approved = data.Application?.Summary.Status == ApplicationStatus.Approved;
        var summary = data.Scope == PersonalContact ? "The customer asks for personal staff contact details or to continue the conversation outside the portal." :
            data.Scope is Terms or LateRepayment
            ? (approved ? "The linked application is approved. " : "") +
              (data.Scope == LateRepayment ? "The customer asks what would happen if repayment is late." :
                  "The customer asks about product terms that the portal cannot verify.")
            : "The customer asks a question outside the portal guidance available to support.";
        var note = data.Scope == PersonalContact ? "Decline to share personal contact details and invite the customer to continue in this support ticket." :
            data.Scope is Terms or LateRepayment
            ? "Direct the customer to their product agreement. Do not infer fees, grace periods, penalties or other effects from the application decision."
            : "Explain the scope of portal support and invite the customer to clarify any application or portal issue.";
        return result with
        {
            Output = output with
            {
                Summary = summary,
                HandlingNotes = [note],
                SuggestedReplies = [new(template.Code, template.Tone, template.Body, null, null)],
                NextActions = [],
                Flags = new(),
            }
        };
    }
}
