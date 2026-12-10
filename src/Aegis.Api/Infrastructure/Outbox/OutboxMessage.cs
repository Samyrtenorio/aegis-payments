using System.Text.Json;

namespace Aegis.Api.Infrastructure.Outbox;

/// <summary>
/// Uma mensagem que PRECISA ser publicada no broker, gravada na mesma
/// transação da mudança de negócio. Se a transação falhar, a mensagem some
/// junto; se der commit, ela com certeza será publicada (eventualmente).
/// </summary>
public sealed class OutboxMessage
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Type { get; init; }
    public required string Payload { get; init; }
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }

    public static OutboxMessage From<T>(T message) where T : notnull => new()
    {
        Type = typeof(T).AssemblyQualifiedName!,
        Payload = JsonSerializer.Serialize(message),
    };
}
