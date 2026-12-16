using System.Text.RegularExpressions;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Tickets;

namespace Banking.Api.Modules.AiAssistant;

// Only fixed descriptions and playbook wording leave this classifier.
internal sealed record CustomerLanguage(AiSentiment Sentiment, bool Repeated, bool Supervisor, bool Security,
    bool Decision, bool SignInIssue, bool ProfileAddress, bool ThirdParty, bool PaymentDispute, bool FormError, bool Recovered, bool Acknowledgement)
{
    private static Regex Cue(string expression) => PiiPatterns.Pattern(@"\b(?:" + expression + @")\b");
    private static readonly Regex Strong = Cue(@"fed up|had enough|sick (?:and tired |to death )?of|tired of|furious|livid|outraged|ridiculous|absurd|unacceptable|appalling|pathetic|disgust(?:ed|ing)|incompetent|useless|hopeless|awful|horrible|terrible|worst|rubbish|garbage|disgrace\w*|what (?:the hell|a joke)|waste of (?:my )?time|wasting my time|piss(?:ed)? off|bullshit|damn|fuck\w*");
    private static readonly Regex Distress = Cue(@"frustrat\w*|upset|unhappy|worried|concerned|angry|alarmed|anxious|stressed|annoy\w*|disappoint\w*|dissatisf\w*|not (?:at all |very )?(?:happy|helpful|satisfied|impressed|acceptable)|(?:no one|nobody) (?:has |is )?(?:respond\w*|repl\w*|listen\w*|help\w*)|keeps? (?:failing|crashing)|still waiting|how (?:many times|much longer)|thanks for nothing");
    private static readonly Regex Negated = Cue(@"(?:no longer|not|never) (?:really |very |at all )?(?:frustrated|upset|angry|mad|unhappy|worried|concerned|annoyed|disappointed|furious|terrible|useless)");
    private static readonly Regex Repetition = Cue(@"again and again|over and over|(?:second|third|fourth|fifth|last) time|(?:twice|three times|multiple times|several times|so many times)|keep getting|keeps (?:asking|sending|showing|failing)|(?:same|repeated) (?:error|problem|issue|reply|response)|still (?:cannot|can't|doesn't|does not|won't|not working|unresolved)|already (?:tried|explained|reported|contacted)|back and forth|going in circles");
    private static readonly Regex Positive = Cue(@"thank(?:s| you)?|helpful|appreciate|grateful|pleased|great|perfect|relieved");
    private static readonly Regex ExplicitAppreciation = Cue(@"thank you so much|(?:really )?helped me(?: out)?|made my day|(?:very|so) grateful");
    private static readonly Regex Resolved = Cue(@"(?:now|finally) (?:works?|working|fixed|resolved)|(?:is|it's|was|that's|that) (?:now )?(?:fixed|resolved|worked)|problem is gone|no further help|all sorted|update worked");
    private static readonly Regex Unresolved = Cue(@"still (?!appreciate|grateful)|(?:cannot|can't|unable to|doesn't|does not|won't) (?:submit|access|sign|log|save|upload|work)|hasn't (?:helped|worked)|not (?:fixed|resolved|working)|(?:but|however) (?:nothing|the error)");
    private static readonly Regex Ask = Cue(@"how|where|which|when|why|(?:can|could) (?:you|i)|please (?:check|help|explain)|i (?:want|need|would like)");
    private static readonly Regex Manager = Cue(@"(?:speak|talk|refer|escalate|transfer|connect|put me through).{0,40}\b(?:manager|supervisor|senior (?:agent|support))|(?:want|need|request|ask for) (?:a |your |the )?(?:manager|supervisor)|manager please");
    private static readonly Regex SecurityReport = Cue(@"(?:someone|somebody|caller|message|email|text|they).{0,55}(?:ask\w*|request\w*).{0,45}(?:otp|code|password|pin)|(?:unfamiliar|unauthori[sz]ed|unrecogni[sz]ed) (?:sign.in|login|access)|(?:sign.in|login|logged in).{0,24}(?:wasn't me|was not me)|account (?:was |has been )?(?:hacked|compromised)");
    private static readonly Regex DecisionRequest = Cue(@"(?:approve|reverse|overturn|guarantee|expedite|fast.track) (?:it|this|my|the|an|approval)|(?:approve|guarantee).{0,35}(?:today|tomorrow)|(?:exact|guaranteed) (?:date|time)|(?:promise|guarantee).{0,25}(?:decision|approval)");
    private static readonly Regex SignIn = Cue(@"login|log in|sign.in|signing in|authenticator|verification code|password reset");
    private static readonly Regex Address = Cue(@"address");
    private static readonly Regex Profile = Cue(@"profile|account (?:address|details)|change my address|update my address");
    private static readonly Regex OtherPerson = Cue(@"(?:my (?:partner|spouse|brother|sister|friend|husband|wife)|someone else|another customer)'?s? (?:application|account|decision|status)");
    private static readonly Regex Payment = Cue(@"charged (?:me )?twice|duplicate (?:charge|debit)|refund (?:my |this |the )?(?:fee|charge|payment)|reverse (?:this |the |my )?(?:charge|transaction|debit)|dispute (?:a |this |the )?(?:payment|transaction|charge)");
    private static readonly Regex FormFailure = Cue(@"(?:browser|form).{0,50}(?:error|freezes?|crash\w*|blank)|error.{0,30}(?:browser|form)");
    private static readonly Regex Continuation = Cue(@"that|same|again|still|it didn't|it did not");
    private static readonly Regex ProductName = Cue(@"savings accounts?|fixed deposits?|credit cards?|personal loans?");

    internal static string? NamedProduct(string text)
    {
        var names = ProductName.Matches(text.ToLowerInvariant()).Select(match => match.Value.TrimEnd('s')).Distinct().ToArray();
        return names.Length == 1 ? names[0] : null;
    }

    public static CustomerLanguage From(string[] messages, string? subject)
    {
        var latest = Normalize(messages.LastOrDefault());
        var previous = Normalize(messages.ElementAtOrDefault(messages.Length - 2));
        var (score, reason) = Tone(latest);
        if (messages.Length == 1 && score == 0 && Tone(Normalize(subject)) is { Score: < 0 } title)
            (score, reason) = (title.Score, "The customer expresses dissatisfaction in the subject of the ticket.");
        var prior = Tone(previous).Score;
        var sentiment = new AiSentiment(score < 0 ? "negative" : score > 0 ? "positive" : "neutral", score, reason,
            messages.Length < 2 ? "unknown" : score > prior ? "improving" : score < prior ? "worsening" : "stable");
        var acknowledgement = score > 0 && !latest.Contains('?') && !Ask.IsMatch(latest) && !Unresolved.IsMatch(latest);
        var topic = latest;
        if (!acknowledgement && Continuation.IsMatch(latest) && latest.Length < 100)
            topic += " " + previous;
        var repeated = Repetition.IsMatch(latest);
        return new(sentiment, repeated, Manager.IsMatch(latest) && !CueNoManager.IsMatch(latest),
            SecurityReport.IsMatch(topic), DecisionRequest.IsMatch(latest), SignIn.IsMatch(topic),
            Address.IsMatch(topic) && Profile.IsMatch(topic), OtherPerson.IsMatch(topic), Payment.IsMatch(topic),
            FormFailure.IsMatch(topic), score > 0 && Resolved.IsMatch(latest), acknowledgement);
    }

    private static readonly Regex CueNoManager = Cue(@"(?:don't|do not|no need to) (?:want|need|speak to|talk to|escalate to) (?:a |the |your )?(?:manager|supervisor)|no (?:manager|supervisor)");
    private static readonly Regex ServiceCriticism = Cue(@"(?:you|support|they) (?:never|won't) (?:listen|reply|respond|help)|taking (?:so long|forever)|(?:what a|this is a) (?:joke|disaster|mess)|had it with|not (?:great|good enough)|(?:yet |another )?copy.paste(?:d)? (?:answer|reply)|(?:stop|quit) (?:ignoring|wasting)");
    private static readonly Regex Unanswered = Cue(@"(?:yet|still) no (?:reply|response|answer|update)|(?:days?|weeks?) (?:and|with) no (?:reply|response|answer|update)|(?:nothing|absolutely nothing) (?:has changed|has been done|works)|(?:time|again) (?:i have|i've|i had) (?:had to |to )?(?:ask|contact|chase|explain)|(?:i'm|i am) done with this");
    private static readonly Regex Hostility = Cue(@"(?:this|service|bank|portal|support) sucks|(?:i )?hate (?:this|your|the way)|(?:you|these|of) (?:absolute )?(?:idiots?|clowns?)|lousy|atrocious|abysmal|outrageous|infuriat\w*|horrendous|utter nonsense|(?:i'm|i am) (?:really |so |very )?mad|pissed off");
    private static string Normalize(string? text) => (text ?? "").Replace('’', '\'').ToLowerInvariant();

    private static (double Score, string Reason) Tone(string text)
    {
        var current = Negated.Replace(text, " ");
        // A later explicit recovery can supersede a description of an earlier failure.
        var clauses = Regex.Split(current, @"\b(?:but|however|although now)\b");
        if (clauses.Length > 1 && Resolved.IsMatch(clauses[^1]) && !Unresolved.IsMatch(clauses[^1]) &&
            !Strong.IsMatch(clauses[^1]) && !Distress.IsMatch(clauses[^1]))
            return (.65, "The customer says the problem is now resolved.");
        if (Strong.IsMatch(current) || Hostility.IsMatch(current)) return (-.9, "The customer uses strongly critical language about the experience.");
        if (Distress.IsMatch(current) || ServiceCriticism.IsMatch(current) || Unanswered.IsMatch(current))
            return (-.65, "The customer expresses distress or dissatisfaction with the service.");
        if (Repetition.IsMatch(current) && (Unresolved.IsMatch(current) || current.Contains("error") || current.Contains("failed") || current.Contains("again and again")))
            return (-.55, "The customer describes repeated difficulty and an unresolved problem.");
        if (Resolved.IsMatch(current) && !Unresolved.IsMatch(current)) return (.65, "The customer reports that the issue is resolved.");
        if ((Positive.IsMatch(current) || ExplicitAppreciation.IsMatch(current)) && !Unresolved.IsMatch(current) && !current.Contains("not helpful") &&
            (ExplicitAppreciation.IsMatch(current) || !(Ask.IsMatch(current) || current.Contains('?')) ||
                current.Contains("helpful") || current.Contains("appreciate") || current.Contains("useful")))
            return (.5, "The customer expresses appreciation.");
        return (0, "The customer describes a situation or asks a question without a clear emotional cue.");
    }

    internal static PlaybookTemplate[] Tailor(PlaybookTemplate[] templates, AssistantTicket ticket)
    {
        var messages = ticket.Messages.Where(m => m.Role == PortalRoles.Customer).Select(m => m.Text).ToArray();
        var language = From(messages, ticket.Subject);
        var product = ticket.Category == "PRODUCT_QUERY" ? NamedProduct(messages.LastOrDefault() ?? "") : null;
        return templates.Select(template =>
        {
            if (template.Code == "T-08" && product != null)
                template = template with { Body = $"Hello {{{{customer_first_name}}}}, open the {product} entry in Products to check its eligibility and required documents before starting an application. You can find it in the catalogue at {{{{portal_link}}}}." };
            if (template.Code == "T-STATUS" && ticket.Category == TicketRules.Complaint && templates.Any(t => t.Guard == "OVERDUE"))
                template = template with { Body = "Hello {{customer_first_name}}, your {{product_name}} application is still marked {{application_status_label}}. The review has taken longer than its target. We can check its progress with Operations and update you through this ticket." };
            return language.Tailor(template, ticket.Category);
        }).ToArray();
    }

    private PlaybookTemplate Tailor(PlaybookTemplate template, string category)
    {
        var body = template.Body;
        if (template.Code is "T-01" or "T-11")
        {
            var guidance = this switch
            {
                { Security: true } => "Please keep passwords and verification codes private. We can refer this report to senior support. Tell us whether you entered a code, without including the code itself.",
                { ThirdParty: true } => "We can discuss your own applications in this ticket. Please ask the account holder to sign in and contact support from their own profile.",
                { PaymentDispute: true } => "This portal handles applications. We cannot see payment transactions or reverse a charge here. Please use the dispute channel provided by your payment provider. Keep account and card numbers out of this ticket.",
                { SignInIssue: true, Repeated: true, Acknowledgement: false } => "You have already tried signing in more than once. At which sign-in step does it stop, and what non-sensitive error message appears there? Please leave out passwords and verification codes.",
                { SignInIssue: true, Acknowledgement: false } => "Does the error appear before or after you enter your credentials? The non-sensitive error message will help us identify the failing step. Please leave out passwords and verification codes.",
                { ProfileAddress: true, Acknowledgement: false } => "Open Profile to review and save your address. If saving fails, tell us which step stops you and the error wording. Please leave your address out of this ticket.",
                { Acknowledgement: true } when category == "TECHNICAL_ISSUE" => "thank you for contacting us with the update. If the issue returns, reply here with the step where it happened.",
                { Supervisor: true } => "I understand you want a supervisor to review this. I can check who is handling the ticket and whether it can be referred to senior support.",
                { Repeated: true } => "You have already tried to resolve this. What happened immediately after the last step you tried? The error wording is enough. Please leave out personal details.",
                { FormError: true } => "Which field or button were you using when the form stopped, and what non-sensitive error message appeared? Please leave out the values you entered.",
                _ when category == TicketRules.Complaint => "Which part is still unresolved, and what outcome would help? I can check the ticket history and explain the next step available to support.",
                _ => null
            };
            if (guidance != null) body = "Hello {{customer_first_name}}, " + guidance;
        }
        if (Decision && template.Code is "T-02" or "T-03" or "T-07" or "T-STATUS" or "A-READY" or "A-BLOCKED" or "K-PENDING")
            body += " Only the reviewer can decide the application. Support can explain its progress but cannot promise an approval or a decision date.";
        if (Supervisor && template.PairedAction == "SEND_STATUS_UPDATE")
            body += " I can also check the senior support route for your complaint.";
        var at = body.IndexOf(", ", StringComparison.Ordinal);
        if (Sentiment.Score < 0 && at >= 0 &&
            body.StartsWith("Hello", StringComparison.Ordinal) && template.Code is not ("T-06" or "T-07"))
        {
            var opening = Repeated ? "I'm sorry you've had to follow up on this. " : "I'm sorry this has been difficult. ";
            var rest = body[(at + 2)..];
            return template with { Body = body[..(at + 2)] + opening + char.ToUpperInvariant(rest[0]) + rest[1..], Tone = "empathetic" };
        }
        return template with { Body = body };
    }
}
