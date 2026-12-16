using System.Diagnostics;
using System.Text.Json;
using Banking.Api.Modules.Audit;
using Banking.Api.Modules.Identity;
using Banking.Api.Modules.Tickets;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static Banking.Api.Foundation.WorkflowCommands;

namespace Banking.Api.Modules.AiAssistant;

internal sealed record AnalysisView(string Status, Guid? Id, string Provider, string Model, string PromptVersion, string? PlaybookVersion,
    DateTimeOffset? ExpiresAt, long? TicketVersion, AiOutput? Analysis, ActionEntry[] Catalog, string[] RuleCodes);
internal sealed record FeedbackInput(string ItemType, int ItemIndex, string Outcome);
internal sealed record PrepareReply(Guid AnalysisId, long RowVersion);
internal sealed record ExecuteSuggestion(Guid AnalysisId, long RowVersion, Guid CommandId, bool Confirmed, JsonElement Parameters);
internal sealed record AssistantIntent(string Intent, string? Draft = null);

internal sealed class AiWorkflows(PortalDbContext db, AiContext contexts, AiGeneration generation,
    ILlmClient provider, AuthSessions sessions, IAuditTrail audit, TimeProvider clock,
    IConfiguration configuration)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);
    private TimeSpan Lifetime => TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("Assistant:CacheMinutes", 5), 1, 30));

    public async Task<IResult> Current(HttpContext http, Guid ticketId)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        var data = await contexts.Get(actor.UserId, ticketId, cancellation);
        if (data is null)
        {
            return Results.NotFound();
        }
        http.Response.Headers.CacheControl = "no-store";
        var latest = await db.AiAnalyses.AsNoTracking().Where(row => row.TicketId == ticketId && row.RequestedBy == actor.UserId)
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).FirstOrDefaultAsync(cancellation);
        if (data.Approved && data.Active && await Fresh(ticketId, actor.UserId, data, cancellation) is { } cached)
        {
            return Results.Ok(View(cached, data, cached.Status, includeOutput: true));
        }
        var unavailable = !data.Approved ? "ASSISTANT_SYNTHETIC_ONLY" : !data.Active ? "ASSISTANT_TICKET_INACTIVE" : null;
        var sameContext = latest is not null && latest.RequestedBy == actor.UserId && latest.ContextKey == data.ContextKey &&
            latest.ExpiresAt > clock.GetUtcNow();
        return Results.Ok(View(latest, data, unavailable is not null ? "UNAVAILABLE" :
            latest is null ? "NOT_ANALYZED" : sameContext ? latest.Status : "STALE", code: unavailable,
            includeStoredRules: sameContext));
    }

    public async Task<IResult> Analyze(HttpContext http, Guid ticketId)
    {
        http.Response.Headers.CacheControl = "no-store";
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        AiCase data;
        AiAnalysis job;
        await using (var transaction = await Locked(cancellation))
        {
            if (!await sessions.ValidateAsync(actor, touch: false))
            {
                return Results.Unauthorized();
            }
            var context = await contexts.Get(actor.UserId, ticketId, cancellation);
            if (context is null) return Results.NotFound();
            data = context;
            if (!data.Active || !data.Approved)
            {
                return Error(409, data.Active ? "ASSISTANT_SYNTHETIC_ONLY" : "ASSISTANT_TICKET_INACTIVE");
            }
            if (await Fresh(ticketId, actor.UserId, data, cancellation) is { } cached)
            {
                return Results.Ok(View(cached, data, cached.Status, includeOutput: true));
            }

            var now = clock.GetUtcNow();
            var inFlight = await db.AiAnalyses.SingleOrDefaultAsync(row => row.TicketId == ticketId && row.Status == "RUNNING", cancellation);
            if (inFlight is not null && inFlight.ExpiresAt > now)
            {
                return Error(409, "ASSISTANT_RUNNING");
            }
            if (await db.AiAnalyses.AnyAsync(row => row.TicketId == ticketId && row.CreatedAt > now - Cooldown, cancellation))
            {
                return Throttled(http, "ASSISTANT_COOLDOWN", 30);
            }
            var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
            var cap = Math.Clamp(configuration.GetValue("Assistant:DailyCap", 40), 1, 100);
            if (await db.AiAnalyses.CountAsync(row => row.RequestedBy == actor.UserId && row.CreatedAt >= day, cancellation) >= cap)
            {
                return Throttled(http, "ASSISTANT_DAILY_CAP", (int)Math.Ceiling((day.AddDays(1) - now).TotalSeconds));
            }
            if (inFlight is not null)
            {
                inFlight.Status = "UNAVAILABLE";
                inFlight.RuleCodes = ["ANALYSIS_INTERRUPTED"];
                await db.SaveChangesAsync(cancellation);
            }
            job = new AiAnalysis
            {
                Id = Guid.NewGuid(),
                TicketId = ticketId,
                RequestedBy = actor.UserId,
                TicketVersion = data.Ticket.Version,
                ContextKey = data.ContextKey,
                ModelId = provider.ModelId,
                PromptVersion = AiContext.PromptVersion,
                PlaybookVersion = data.PlaybookVersion,
                CreatedAt = now,
                ExpiresAt = now.AddMinutes(2),
            };
            db.AiAnalyses.Add(job);
            await Audit(http, actor, "AI_ANALYSIS_REQUESTED", job.Id);
            await transaction.CommitAsync(cancellation);
        }

        var elapsed = Stopwatch.StartNew();
        var (validation, response) = await generation.Run(data, cancellation);
        await using (var transaction = await Locked(cancellation))
        {
            var current = await sessions.ValidateAsync(actor, touch: false) ? await contexts.Get(actor.UserId, ticketId, cancellation) : null;
            var latest = await db.AiAnalyses.AsNoTracking().SingleAsync(row => row.Id == job.Id, cancellation);
            if (latest.Status != "RUNNING") return Error(409, "ASSISTANT_STALE");
            job.LatencyMs = elapsed.ElapsedMilliseconds;
            job.ModelId = response?.Model ?? provider.ModelId;
            job.InputTokens = response?.InputTokens;
            job.OutputTokens = response?.OutputTokens;
            job.ExpiresAt = clock.GetUtcNow() + Lifetime;
            var stale = current is not { Approved: true, Active: true } || current.ContextKey != job.ContextKey;
            job.Status = stale ? "STALE" : validation.Output is null ? "UNAVAILABLE" : validation.Rules.Length > 0 ? "PARTIAL" : "READY";
            job.RuleCodes = stale ? ["ASSISTANT_STALE"] : validation.Rules;
            job.Output = !stale && validation.Output is not null ? JsonSerializer.Serialize(validation.Output, Json) : null;
            await Audit(http, actor, "AI_ANALYSIS_FINISHED", job.Id);
            await transaction.CommitAsync(cancellation);
            if (current is null) return Results.NotFound();
            return Results.Ok(View(job, current, job.Status, includeOutput: !stale));
        }
    }

    public async Task<IResult> Prepare(HttpContext http, Guid ticket, int index, PrepareReply request)
    {
        var (data, row, error) = await Use(http, ticket, request.AnalysisId, request.RowVersion);
        if (error is not null) return error;
        var replies = Output(row!)!.SuggestedReplies;
        if (index < 0 || index >= replies.Length) return Results.NotFound();
        var reply = replies[index];
        if (AiValidator.RenderReply(reply, data!) is not { } draft)
        {
            return Error(409, "ASSISTANT_STALE");
        }
        await Audit(http, SessionIdentity.From(http.User)!, "AI_DRAFT_PREPARED", row!.Id);
        return Results.Ok(new AssistantIntent("REPLY_COMPOSER", draft));
    }

    public async Task<IResult> Feedback(HttpContext http, Guid analysisId, FeedbackInput input)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        var row = await db.AiAnalyses.AsNoTracking().SingleOrDefaultAsync(item => item.Id == analysisId && item.RequestedBy == actor.UserId, cancellation);
        if (row is null) return Results.NotFound();
        var (_, current, error) = await Use(http, row.TicketId, row.Id, row.TicketVersion);
        if (error is not null) return error;
        var output = Output(current!)!;
        var count = input.ItemType switch { "reply" => output.SuggestedReplies.Length, "action" => output.NextActions.Length, _ => 0 };
        if (input.ItemIndex < 0 || input.ItemIndex >= count || input.Outcome is not ("accepted" or "edited" or "rejected"))
        {
            return Error(400, "ASSISTANT_FEEDBACK_INVALID");
        }
        var previous = await db.AiFeedback.SingleOrDefaultAsync(item => item.AnalysisId == row.Id && item.AgentId == actor.UserId &&
            item.ItemType == input.ItemType && item.ItemIndex == input.ItemIndex, cancellation);
        if (previous is not null) return previous.Outcome == input.Outcome ? Results.NoContent() : Error(409, "ASSISTANT_FEEDBACK_RECORDED");
        db.AiFeedback.Add(new AiFeedback
        {
            Id = Guid.NewGuid(),
            AgentId = actor.UserId,
            AnalysisId = row.Id,
            ItemType = input.ItemType,
            ItemIndex = input.ItemIndex,
            Outcome = input.Outcome,
            CreatedAt = clock.GetUtcNow()
        });
        await Audit(http, actor, "AI_FEEDBACK_RECORDED", row.Id);
        return Results.NoContent();
    }

    public async Task<IResult> Action(HttpContext http, Guid ticket, string id, ExecuteSuggestion request,
        TicketWorkflows workflows, TicketEscalations escalations)
    {
        var (data, row, error) = await Use(http, ticket, request.AnalysisId, request.RowVersion);
        if (error is not null) return error;
        var choice = Output(row!)!.NextActions.SingleOrDefault(item => item.Id == id);
        var rule = data!.Actions.SingleOrDefault(item => item.Id == id);
        if (choice is null || rule is not { Available: true } || AiValidator.Parameters(request.Parameters) is not { } parameters ||
            !rule.Allows(parameters) || parameters.Count != choice.Parameters.Count ||
            !parameters.All(pair => choice.Parameters.GetValueOrDefault(pair.Key) == pair.Value))
        {
            return Error(409, "ASSISTANT_ACTION_UNAVAILABLE");
        }

        if (id == "SEND_STATUS_UPDATE")
        {
            var status = AiValidator.StatusReply(data, parameters);
            if (status is null || AiValidator.RenderReply(status, data) is not { } reply)
                return Error(409, "ASSISTANT_ACTION_UNAVAILABLE");
            return await Intent("REPLY_COMPOSER", reply);
        }
        if (id == "ADD_INTERNAL_NOTE") return await Intent("NOTE_COMPOSER");
        if (id == "LINK_APPLICATION") return await Intent("APPLICATION_SELECTOR");
        if (id == "REQUEST_DOC_RESUBMISSION" && data.Application?.Documents.SingleOrDefault(doc => doc.Type == parameters["doc_type"])
            is { ReplacementPermitted: true } document)
        {
            var text = $"Please open your application dashboard to replace the requested {AiContext.Label(document.Type)} using the correct replacement file.";
            return await Intent("REPLY_COMPOSER", text);
        }
        if (!request.Confirmed || request.CommandId == Guid.Empty)
        {
            return Error(400, "CONFIRMATION_REQUIRED");
        }
        var result = id switch
        {
            "ESCALATE_TO_REVIEWER" => await Escalate(TicketEscalations.Reviewer, parameters["reason_code"]),
            "ESCALATE_TO_SENIOR_AGENT" => await Escalate(TicketEscalations.Senior, parameters["reason_code"]),
            "FLAG_COMPLIANCE_RISK" => await Escalate(TicketEscalations.Compliance, parameters["reason_code"]),
            "REQUEST_DOC_RESUBMISSION" => await Escalate(TicketEscalations.Reviewer, "DOCUMENT_REVIEW"),
            "CHANGE_PRIORITY" => await workflows.Change(http, ticket, new(request.CommandId, request.RowVersion,
                "priority", true, parameters["priority"]), true),
            "CLOSE_TICKET" => await workflows.Change(http, ticket, new(request.CommandId, request.RowVersion, "close", true), true),
            _ => Error(409, "ASSISTANT_ACTION_UNAVAILABLE"),
        };
        if (result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 })
        {
            await Audit(http, SessionIdentity.From(http.User)!, "AI_ACTION_CONFIRMED", row!.Id);
        }
        return result;

        Task<IResult> Escalate(string kind, string reason) => escalations.Raise(http, ticket,
            new(request.CommandId, request.RowVersion, kind, reason, true));
        async Task<IResult> Intent(string intent, string? text = null)
        {
            await Audit(http, SessionIdentity.From(http.User)!, "AI_ACTION_PREPARED", row!.Id);
            return Results.Ok(new AssistantIntent(intent, text));
        }
    }

    private async Task<(AiCase? Data, AiAnalysis? Row, IResult? Error)> Use(HttpContext http, Guid ticket, Guid analysis, long version)
    {
        var actor = SessionIdentity.From(http.User)!;
        var cancellation = http.RequestAborted;
        var data = await contexts.Get(actor.UserId, ticket, cancellation);
        if (data is null) return (null, null, Results.NotFound());
        var row = await db.AiAnalyses.AsNoTracking().SingleOrDefaultAsync(item => item.Id == analysis && item.TicketId == ticket &&
            item.RequestedBy == actor.UserId, cancellation);
        if (row is null) return (null, null, Results.NotFound());
        if (!data.Approved || !data.Active || row.ContextKey != data.ContextKey || data.Ticket.Version != version ||
            row.ExpiresAt <= clock.GetUtcNow() || row.Output is null)
        {
            return (null, null, Error(409, "ASSISTANT_STALE"));
        }
        return (data, row, null);
    }

    private Task<AiAnalysis?> Fresh(Guid ticket, Guid actor, AiCase data, CancellationToken cancellation)
    {
        var now = clock.GetUtcNow();
        return db.AiAnalyses.AsNoTracking().Where(row => row.TicketId == ticket && row.RequestedBy == actor &&
            row.ContextKey == data.ContextKey && row.ExpiresAt > now && row.Output != null)
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).FirstOrDefaultAsync(cancellation);
    }

    private AnalysisView View(AiAnalysis? row, AiCase data, string status, bool includeOutput = false,
        string? code = null, bool includeStoredRules = true) =>
        new(status, row?.Id, row?.ModelId == GeminiClient.Model ? "Gemini" : provider.ProviderName,
            row?.ModelId ?? provider.ModelId, AiContext.PromptVersion, row?.PlaybookVersion, row?.ExpiresAt,
            row?.TicketVersion, includeOutput && row is not null ? DisplayOutput(row, data) : null, data.Actions,
            code is not null ? [code] : includeStoredRules ? row?.RuleCodes ?? [] : []);

    private static AiOutput? Output(AiAnalysis row) => row.Output is null ? null : JsonSerializer.Deserialize<AiOutput>(row.Output, Json);

    private static AiOutput? DisplayOutput(AiAnalysis row, AiCase data)
    {
        var output = Output(row);
        if (output is null) return null;
        return output with
        {
            SuggestedReplies = output.SuggestedReplies.Select(reply =>
            {
                var text = AiValidator.RenderReply(reply, data);
                return reply with { Text = text ?? "This draft is unavailable. Analyze the ticket again." };
            }).ToArray()
        };
    }

    private async Task<IDbContextTransaction> Locked(CancellationToken cancellation)
    {
        var transaction = await db.Database.BeginTransactionAsync(cancellation);
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(91824001)", cancellation);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private Task Audit(HttpContext http, SessionIdentity actor, string action, Guid id) => audit.AppendAsync(action, "AI_ANALYSIS", id,
        actor.UserId, actor.Role, http.TraceIdentifier, http.Connection.RemoteIpAddress?.ToString());

    private static IResult Throttled(HttpContext http, string code, int seconds)
    {
        http.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Error(429, code);
    }
}
