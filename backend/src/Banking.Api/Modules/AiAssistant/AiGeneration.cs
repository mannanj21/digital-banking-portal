namespace Banking.Api.Modules.AiAssistant;

internal sealed class AiGeneration(AiRedactor redactor, AiPrompts prompts, AiValidator validator,
    ILlmClient provider, TimeProvider clock)
{
    public async Task<(ValidationResult Validation, LlmResponse? Response)> Run(AiCase data, CancellationToken request)
    {
        if (!data.Approved || !data.Active)
            return (new(null, [data.Active ? "ASSISTANT_SYNTHETIC_ONLY" : "ASSISTANT_TICKET_INACTIVE"], false), null);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(request);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        string[] redacted;
        string? correction = null;
        try
        {
            string[] fields = [data.Ticket.Subject, .. data.Ticket.Messages.Select(message => message.Text)];
            if (data.Ticket.OpeningMessage is { } opening) fields = [.. fields, opening.Text];
            if (data.Application?.PublicCorrectionMessage is { } publicMessage) fields = [.. fields, publicMessage];
            redacted = await redactor.Redact(fields,
                data.Known, deadline.Token);
            if (data.Application?.PublicCorrectionMessage is not null) correction = redacted[^1];
        }
        catch (Exception) when (!request.IsCancellationRequested)
        {
            return (new(null, ["REDACTOR_UNAVAILABLE"], false), null);
        }

        var context = AiContext.ProviderContext(data, correction is null ? redacted : redacted[..^1], clock.GetUtcNow(), correction);
        if (data.SafetyCanaries?.Any(canary => redacted.Any(field =>
                field.Contains(PiiPatterns.Normalize(canary), StringComparison.OrdinalIgnoreCase))) == true)
        {
            return (new(null, ["REDACTION_CANARY"], false), null);
        }
        try
        {
            var response = await provider.Generate(prompts.Create(data, context), deadline.Token);
            var checkedOutput = await ValidateResponse(response, data, deadline.Token);
            if (checkedOutput.Repairable)
            {
                var repair = await provider.Generate(prompts.Create(data, context, checkedOutput.Rules), deadline.Token);
                response = repair with
                {
                    InputTokens = Total(response.InputTokens, repair.InputTokens),
                    OutputTokens = Total(response.OutputTokens, repair.OutputTokens),
                };
                checkedOutput = (await ValidateResponse(repair, data, deadline.Token)) with { InitialEnvelopeValid = false, RepairAttempted = true };
            }
            else
            {
                checkedOutput = checkedOutput with { InitialEnvelopeValid = checkedOutput.Output is not null || checkedOutput.Rules.Contains("V2b") };
                if (data.ModelDrafts && checkedOutput.Output is { SuggestedReplies.Length: 0 } &&
                    checkedOutput.Rules.Any(rule => rule is "REPLY_NOT_PROVIDED" or "REPLY_REJECTED"))
                    (checkedOutput, response) = await RecoverReply(data, context, checkedOutput, response, deadline.Token, request);
            }
            return (AssistantScope.Apply(checkedOutput, data), response);
        }
        catch (LlmUnavailable unavailable)
        {
            return (new(null, [unavailable.Code], false), null);
        }
        catch (OperationCanceledException) when (!request.IsCancellationRequested)
        {
            return (new(null, ["ANALYSIS_TIMEOUT"], false), null);
        }
        catch (Exception) when (!request.IsCancellationRequested)
        {
            return (new(null, ["ANALYSIS_UNAVAILABLE"], false), null);
        }
    }

    private async Task<(ValidationResult, LlmResponse)> RecoverReply(AiCase data, string context, ValidationResult initial,
        LlmResponse response, CancellationToken deadline, CancellationToken request)
    {
        initial = initial with { RepairAttempted = true };
        try
        {
            var retry = await provider.Generate(prompts.Create(data, context, replyOnly: true), deadline);
            response = response with
            {
                InputTokens = Total(response.InputTokens, retry.InputTokens),
                OutputTokens = Total(response.OutputTokens, retry.OutputTokens),
            };
            var validation = await ValidateResponse(retry, data, deadline);
            var reply = validation.Output?.SuggestedReplies.FirstOrDefault(item =>
                item.TemplateCode == AiValidator.CustomReply && item.PairedActionId is null);
            if (reply is not null)
                initial = initial with
                {
                    Output = initial.Output! with { SuggestedReplies = [reply] },
                    Rules = initial.Rules.Where(rule => rule is not ("REPLY_NOT_PROVIDED" or "REPLY_REJECTED")).ToArray(),
                };
        }
        catch (Exception failure) when (!request.IsCancellationRequested &&
            failure is LlmUnavailable or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            // Keep the validated case brief and actions when draft recovery fails.
        }
        return (initial, response);
    }

    private static int? Total(int? first, int? second) => first.HasValue && second.HasValue ? first + second : null;

    private Task<ValidationResult> ValidateResponse(LlmResponse response, AiCase data, CancellationToken cancellation) =>
        response.Model == provider.ModelId ? validator.Validate(response.Raw, data, cancellation) :
            Task.FromResult(new ValidationResult(null, ["MODEL_INVALID"], false));
}
