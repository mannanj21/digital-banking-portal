using System.Security.Cryptography;
using System.Text.Json;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Foundation;

internal sealed class WorkflowCommand
{
    public Guid ActorId { get; set; }
    public Guid CommandId { get; set; }
    public required string Fingerprint { get; set; }
    public Guid ResultId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class WorkflowCommands(PortalDbContext db, TimeProvider clock)
{
    public static string Fingerprint(string name, object input) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { name, input })));

    public Task<WorkflowCommand?> Find(Guid actorId, Guid commandId, CancellationToken cancellationToken) => db.WorkflowCommands
        .AsNoTracking().SingleOrDefaultAsync(command => command.ActorId == actorId && command.CommandId == commandId, cancellationToken);

    public void Record(Guid actorId, Guid commandId, string fingerprint, Guid resultId) => db.WorkflowCommands.Add(new WorkflowCommand
    {
        ActorId = actorId,
        CommandId = commandId,
        Fingerprint = fingerprint,
        ResultId = resultId,
        CreatedAt = clock.GetUtcNow(),
    });

    public static IResult Error(int status, string code) => Results.Problem(statusCode: status,
        extensions: new Dictionary<string, object?> { ["code"] = code });

    public static void Configure(ModelBuilder model) => model.Entity<WorkflowCommand>(entity =>
    {
        entity.ToTable("workflow_commands").HasKey(command => new { command.ActorId, command.CommandId });
        entity.Property(command => command.Fingerprint).HasMaxLength(64);
    });
}
