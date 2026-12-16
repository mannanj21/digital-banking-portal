namespace Banking.Api.Modules.AiAssistant;

internal sealed class AiGeneration(AiRedactor redactor, AiPrompts prompts, AiValidator validator,
    ILlmClient provider, TimeProvider clock, GeminiClient? fallback = null, ILogger<AiGeneration>? logger = null)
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
            ValidationResult validation;
            LlmResponse? response;
            string? reason;
            try
            {
                (validation, response) = await GeneratePrimary(data, context, deadline.Token, request);
                reason = validation.Rules.Any(BlocksFallback) ? null :
                    validation.Output is null ? "GROQ_INVALID_OUTPUT" :
                    NeedsReply(validation) ? "GROQ_NO_USABLE_REPLY" : null;
            }
            catch (LlmUnavailable failure) when (CanFallback(failure.Code))
            {
                validation = new(null, [failure.Code], false);
                response = null;
                reason = failure.Code;
            }

            if (fallback is not null && reason is not null && !deadline.IsCancellationRequested)
            {
                request.ThrowIfCancellationRequested();
                logger?.LogInformation("Selecting Gemini demo fallback after {Reason}", reason);
                try
                {
                    var alternative = await Send(fallback, prompts.Create(data, context), deadline.Token);
                    var checkedAlternative = await ValidateResponse(fallback, alternative, data, deadline.Token);
                    if (checkedAlternative.Output is not null &&
                        (validation.Output is null || checkedAlternative.Output.SuggestedReplies.Length > 0))
                        (validation, response) = (checkedAlternative with
                        {
                            InitialEnvelopeValid = validation.InitialEnvelopeValid,
                            RepairAttempted = validation.RepairAttempted,
                        }, alternative);
                    else if (validation.Output is null)
                        (validation, response) = (checkedAlternative, alternative);
                }
                catch (LlmUnavailable failure) when (!request.IsCancellationRequested)
                {
                    if (validation.Output is null) validation = new(null, [.. validation.Rules, failure.Code], false);
                }
                catch (OperationCanceledException) when (!request.IsCancellationRequested && validation.Output is not null)
                {
                    // An incomplete fallback must not remove previously validated suggestions.
                }
            }
            request.ThrowIfCancellationRequested();
            return (AssistantScope.Apply(validation, data), response);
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

    private async Task<(ValidationResult, LlmResponse)> GeneratePrimary(AiCase data, string context,
        CancellationToken deadline, CancellationToken request)
    {
        var response = await Send(provider, prompts.Create(data, context), deadline);
        var validation = await ValidateResponse(provider, response, data, deadline);
        if (validation.Repairable)
        {
            var repair = await Send(provider, prompts.Create(data, context, validation.Rules), deadline);
            return ((await ValidateResponse(provider, repair, data, deadline)) with
            { InitialEnvelopeValid = false, RepairAttempted = true }, WithUsage(repair, response));
        }
        validation = validation with { InitialEnvelopeValid = validation.Output is not null || validation.Rules.Contains("V2b") };
        return data.ModelDrafts && NeedsReply(validation)
            ? await RecoverReply(data, context, validation, response, deadline, request)
            : (validation, response);
    }

    private async Task<(ValidationResult, LlmResponse)> RecoverReply(AiCase data, string context, ValidationResult initial,
        LlmResponse response, CancellationToken deadline, CancellationToken request)
    {
        initial = initial with { RepairAttempted = true };
        try
        {
            var retry = await Send(provider, prompts.Create(data, context, replyOnly: true), deadline);
            response = WithUsage(response, retry);
            var validation = await ValidateResponse(provider, retry, data, deadline);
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
            failure is LlmUnavailable or OperationCanceledException)
        {
            if (failure is LlmUnavailable rejected && BlocksFallback(rejected.Code))
                initial = initial with { Rules = [.. initial.Rules, rejected.Code] };
        }
        return (initial, response);
    }

    private async Task<LlmResponse> Send(ILlmClient target, LlmRequest request, CancellationToken deadline)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(deadline);
        if (fallback is not null && target == provider)
            attempt.CancelAfter(TimeSpan.FromSeconds(9));
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var prefix = target.ProviderName.ToUpperInvariant();
        try
        {
            deadline.ThrowIfCancellationRequested();
            var response = await target.Generate(request, attempt.Token);
            logger?.LogInformation("{Provider} model {Model} completed in {Milliseconds} ms using {InputTokens} input and {OutputTokens} output tokens",
                target.ProviderName, target.ModelId, elapsed.ElapsedMilliseconds, response.InputTokens, response.OutputTokens);
            return response;
        }
        catch (Exception failure) when (failure is LlmUnavailable or HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
        {
            var code = failure switch
            {
                LlmUnavailable rejected => rejected.Code,
                System.Text.Json.JsonException => prefix + "_RESPONSE_INVALID",
                OperationCanceledException => prefix + "_TIMEOUT",
                _ => prefix + "_UNAVAILABLE",
            };
            logger?.LogInformation("{Provider} model {Model} returned {Outcome} in {Milliseconds} ms",
                target.ProviderName, target.ModelId, code, elapsed.ElapsedMilliseconds);
            deadline.ThrowIfCancellationRequested();
            throw new LlmUnavailable(code);
        }
    }

    private static bool NeedsReply(ValidationResult validation) =>
        validation.Output is { SuggestedReplies.Length: 0 } &&
        validation.Rules.Any(rule => rule is "REPLY_NOT_PROVIDED" or "REPLY_REJECTED");

    private static bool CanFallback(string code) => code is "GROQ_QUOTA" or "GROQ_TIMEOUT" or "GROQ_UNAVAILABLE" or
        "GROQ_RESPONSE_INVALID" or "GROQ_RESPONSE_LIMIT" or "GROQ_OUTPUT_TRUNCATED" or "GROQ_INCOMPLETE";

    private static bool BlocksFallback(string code) =>
        code == "V9" || code.StartsWith("GROQ_", StringComparison.Ordinal) && !CanFallback(code);

    private static LlmResponse WithUsage(LlmResponse first, LlmResponse second) => first with
    {
        InputTokens = first.InputTokens + second.InputTokens,
        OutputTokens = first.OutputTokens + second.OutputTokens,
    };

    private Task<ValidationResult> ValidateResponse(ILlmClient target, LlmResponse response, AiCase data, CancellationToken cancellation) =>
        response.Model == target.ModelId && response.Provider == target.ProviderName ? validator.Validate(response.Raw, data, cancellation) :
            Task.FromResult(new ValidationResult(null, ["MODEL_INVALID"], false));
}
