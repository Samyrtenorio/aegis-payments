using System.Text.Json;
using Aegis.Api.Infrastructure.Persistence;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Api.Infrastructure.Outbox;

/// <summary>
/// Processo em background que lê a tabela de outbox e publica no RabbitMQ.
///
/// Pontos importantes para explicar em entrevista:
/// 1. <c>FOR UPDATE SKIP LOCKED</c>: várias réplicas da API podem rodar este
///    publisher ao mesmo tempo sem pegar a mesma linha (sem lock distribuído).
/// 2. A garantia é at-least-once: se o processo cair DEPOIS de publicar e ANTES
///    do commit, a mensagem é publicada de novo. Por isso os consumers são idempotentes.
/// 3. Falhas incrementam <c>Attempts</c>; depois de N tentativas a mensagem fica
///    "parada" para investigação (equivalente a uma dead-letter).
/// </summary>
public sealed class OutboxPublisher(
    IServiceScopeFactory scopeFactory,
    ILogger<OutboxPublisher> logger) : BackgroundService
{
    private const int BatchSize = 50;
    private const int MaxAttempts = 10;
    private static readonly TimeSpan IdleDelay = TimeSpan.FromMilliseconds(500);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var published = 0;
            try
            {
                published = await PublishBatchAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Falha no ciclo do outbox publisher");
            }

            // Se o lote veio cheio, provavelmente há mais: não espera.
            if (published < BatchSize)
                await Task.Delay(IdleDelay, stoppingToken);
        }
    }

    private async Task<int> PublishBatchAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AegisDbContext>();
        var publisher = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var batch = await db.OutboxMessages
            .FromSql($"""
                SELECT * FROM "OutboxMessages"
                WHERE "ProcessedAt" IS NULL AND "Attempts" < {MaxAttempts}
                ORDER BY "OccurredAt"
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);

        foreach (var msg in batch)
        {
            try
            {
                var type = Type.GetType(msg.Type, throwOnError: true)!;
                var payload = JsonSerializer.Deserialize(msg.Payload, type)!;
                await publisher.Publish(payload, type, ct);
                msg.ProcessedAt = DateTimeOffset.UtcNow;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                msg.Attempts++;
                msg.LastError = ex.Message;
                logger.LogWarning(ex, "Falha ao publicar outbox {Id} (tentativa {Attempt})", msg.Id, msg.Attempts);
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return batch.Count;
    }
}
