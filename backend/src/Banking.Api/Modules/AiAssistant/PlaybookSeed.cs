namespace Banking.Api.Modules.AiAssistant;

internal static class PlaybookSeed
{
    public static readonly PlaybookTemplate[] Templates =
    [
        new("T-01", "GENERAL", "empathetic", "Hello {{customer_first_name}}, thank you for contacting us. We understand your concern and are reviewing your request. We will provide an update through this support ticket once further information is available.", "GREETING", null),
        new("T-02", "APPLICATION_STATUS", "concise", "Hello {{customer_first_name}}, your {{product_name}} application ({{application_ref}}) is currently under review. You can track its progress through your application dashboard. We will notify you when its status changes.", "UNDER_REVIEW", "SEND_STATUS_UPDATE"),
        new("T-03", "APPLICATION_STATUS", "formal", "Hello {{customer_first_name}}, additional information is required to continue reviewing your application {{application_ref}}. Please open your application dashboard and complete the outstanding information request before resubmitting.", "INFO", "SEND_STATUS_UPDATE"),
        new("T-04", "KYC_DOCUMENTS", "concise", "Hello {{customer_first_name}}, we were unable to verify your submitted {{document_type_label}}. Please upload a suitable replacement through your application dashboard and resubmit the requested information.", "REJECTED_DOCUMENT", "REQUEST_DOC_RESUBMISSION"),
        new("T-05", "KYC_DOCUMENTS", "formal", "Hello {{customer_first_name}}, your uploaded {{document_type_label}} could not be accepted by our document checks. Please upload a valid replacement in PDF, JPEG or PNG format within the permitted file size.", "BLOCKED_DOCUMENT", "REQUEST_DOC_RESUBMISSION"),
        new("T-06", "APPLICATION_STATUS", "empathetic", "Hello {{customer_first_name}}, we apologize for the delay in reviewing your application {{application_ref}}. We understand the inconvenience this may cause. We are checking the current status and will share an update when further information is available.", "OVERDUE", "ESCALATE_TO_REVIEWER"),
        new("T-07", "APPLICATION_STATUS", "empathetic", "Hello {{customer_first_name}}, unfortunately, your {{product_name}} application was not approved. {{rejection_reason_label}} You can review the decision through your application dashboard. Please contact us if you require further clarification.", "REJECTED", "SEND_STATUS_UPDATE"),
        new("T-08", "PRODUCT_QUERY", "concise", "Hello {{customer_first_name}}, you can find the available banking products, eligibility requirements and required documents in our product catalogue. Please visit {{portal_link}} to explore these details.", "CATALOGUE", null),
        new("T-09", "GENERAL", "formal", "Hello {{customer_first_name}}, your concern has been referred to the appropriate team for further review. We will provide an update through this support ticket when additional information becomes available.", "ESCALATED", null),
        new("T-10", "FRAUD_SECURITY", "empathetic", "Hello {{customer_first_name}}, we take your security concern seriously. Your request requires specialist review. Please do not share passwords, OTPs, PINs or full card details in this ticket.", "FRAUD", "ESCALATE_TO_SENIOR_AGENT"),
        new("T-11", "GENERAL", "concise", "Hello {{customer_first_name}}, could you please provide a brief description of the issue you are experiencing, including any non-sensitive error message? Please do not include confidential banking information or login credentials.", "CLARIFY", null),
        new("T-12", "GENERAL", "formal", "Hello {{customer_first_name}}, your support request has been marked as resolved. If you experience another issue or require further assistance, please contact our support team through the portal.", "RESOLVED", "CLOSE_TICKET"),
        new("K-LIMIT", "KYC_DOCUMENTS", "empathetic", "Hello {{customer_first_name}}, the upload limit has been reached for a required document. We can review the failed attempts through this ticket. If another upload is needed, we can guide you through withdrawing this application and starting a new one.", "DOCUMENT_LIMIT", null),
        new("K-REVIEW", "KYC_DOCUMENTS", "formal", "Hello {{customer_first_name}}, a document needs reviewer attention. Please check your application for a correction request before attempting another upload. We can refer the document to Operations through this ticket.", "DOCUMENT_REVIEW", null),
        new("K-RETURN", "KYC_DOCUMENTS", "concise", "Hello {{customer_first_name}}, your current documents have passed the upload checks. Open the information request, complete any outstanding corrections and select Resubmit application to return it to the reviewer.", "RETURN_CORRECTIONS", null),
        new("K-PENDING", "KYC_DOCUMENTS", "concise", "Hello {{customer_first_name}}, your application is under review. Your current documents have passed the upload checks. Watch Updates for the decision or a new request from the reviewer.", "CLEAN_REVIEW", null),
        new("A-BLOCKED", "GENERAL", "concise", "Hello, your {{product_name}} application is still a draft. Before submitting it, complete these steps. {{submission_blockers_label}} Then return to the application and select Submit application.", "DRAFT_BLOCKED", "SEND_STATUS_UPDATE"),
        new("A-READY", "GENERAL", "concise", "Hello, the submission checks for your {{product_name}} draft are complete. Open the application and select Submit application to send it for review. The reviewer makes the application decision after submission.", "DRAFT_READY", "SEND_STATUS_UPDATE"),
        new("A-CORRECT", "GENERAL", "concise", "Hello, your {{product_name}} application has an open information request. Before resubmitting, complete these steps. {{submission_blockers_label}} Confirm the requested profile fields when prompted and select Resubmit application.", "CORRECTIONS_BLOCKED", "SEND_STATUS_UPDATE"),
        new("A-INACTIVE", "GENERAL", "concise", "Hello, this {{product_name}} application is marked {{application_status_label}} and cannot be submitted or edited. You can start a new application from Products. The previous application remains in your history.", "APPLICATION_INACTIVE", "SEND_STATUS_UPDATE"),
        new("A-LINK", "GENERAL", "concise", "Hello, please confirm which application you need help with. We can link it to this ticket and check its current requirements before giving application-specific instructions.", "APPLICATION_UNLINKED", null),
        new("T-STATUS", "GENERAL", "concise", "Hello {{customer_first_name}}, your application {{application_ref}} is currently marked {{application_status_label}}. You can view the current details through your application dashboard.", "GENERIC_STATUS", "SEND_STATUS_UPDATE"),
    ];

    public static readonly PlaybookPolicy[] Policies =
    [
        new("P-01", "Never guarantee an application's approval or rejection outcome."),
        new("P-02", "State only configured service targets. Never invent deadlines or exact completion dates."),
        new("P-03", "Never expose full PAN, Aadhaar, account numbers, credentials or internal notes."),
        new("P-04", "Never request passwords, OTPs, PINs or full card details."),
        new("P-05", "Explain rejection only using approved customer-facing reason labels."),
        new("P-06", "Fraud and security tickets require senior-agent handling."),
        new("P-07", "Acknowledge complaints professionally and follow configured escalation rules."),
        new("P-08", "Provide supported product facts only. Do not give investment or borrowing recommendations."),
        new("P-09", "Never recommend or claim an unavailable system action."),
        new("P-10", "Never disclose another customer's information."),
        new("P-11", "Every customer-facing reply requires human confirmation."),
        new("P-12", "Request uploads only through permitted application workflows."),
        new("P-13", "Use only the approved portal link."),
        new("P-14", "Use controlled synthetic context with mandatory redaction."),
    ];
}

internal sealed record AiSample(string Category, string Subject, string Message, string FollowUp);

internal static class AiSamples
{
    internal const string ApprovedLoanSubject = "Time exceed clarification";
    internal const string ApprovedLoanMessage = "Thank you so much for the loan! really helped me out! wanted to know what would happen in case i am a little late in returning the loan amount?";
    public static readonly AiSample[] All =
    [
        new("KYC_DOCUMENTS", "Address proof and application review", "My address proof needed a correction. Can you check whether I still need to replace it, resubmit the application, or wait for the reviewer?", "The replacement passed its scan. What happens next?"),
        new("KYC_DOCUMENTS", "Document upload limit reached", "My third document attempt failed. The upload button is gone. How can I get help with this application?", "Please check what I can do within the remaining application options."),
        new("APPLICATION_STATUS", "Decision on my application", "I received an update on my application. Can you explain its current decision, whether there is a recorded reason and who needs to act next?", "Is there anything outstanding on this application?"),
        new("PRODUCT_QUERY", "Documents needed for a new product", "I have an existing application and want to apply for another product. Where can I check its own eligibility and document requirements?", "Where do I find the requirements before starting another application?"),
        new("FRAUD_SECURITY", "Unexpected security message", "I received an unexpected message asking for a verification code while my application was under review. How can I report it safely?", "I have kept the code private."),
        new("COMPLAINT", "Following up on a delayed review", "My submitted application is still awaiting a decision. Can you check whether anything is outstanding before escalating the delay?", "I would like an update through this ticket."),
        new("PRODUCT_QUERY", ApprovedLoanSubject, ApprovedLoanMessage, "Could you tell me where to confirm the late payment rules in the product terms?")
    ];
}
