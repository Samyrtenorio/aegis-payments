using Aegis.Api.Features.Payments;
using Aegis.Api.Infrastructure.Persistence;
using Aegis.Api.Infrastructure.Realtime;
using Aegis.Contracts;
using Aegis.Domain;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Api.Features.Compliance;

/// <summary>
/// Recebe a decisão do Compliance Worker e aplica na ordem.
///
/// Idempotência no consumer: o RabbitMQ entrega "pelo menos uma vez". Se a
/// mesma decisão chegar duas vezes, <see cref="PaymentOrder.ApplyDecision"/>
/// retorna false na segunda (a ordem já saiu de PendingCompliance) e nada muda.
/// Ou seja: a idempotência vem da máquina de estados, sem tabela extra.
/// </summary>
public sealed class ComplianceDecisionConsumer(
    AegisDbContext db,
    PaymentEventsBroadcaster events,
    ILogger<ComplianceDecisionConsumer> logger) : IConsumer<ComplianceDecisionMade>
{
    public async Task Consume(ConsumeContext<ComplianceDecisionMade> context)
    {
        var msg = context.Message;
        var order = await db.PaymentOrders.SingleOrDefaultAsync(p => p.Id == msg.PaymentId, context.CancellationToken);
        if (order is null)
        {
            logger.LogWarning("Decisão para ordem inexistente {PaymentId}", msg.PaymentId);
            return;
        }

        var verdict = Enum.TryParse<ComplianceVerdict>(msg.Verdict, ignoreCase: true, out var v)
            ? v
            : ComplianceVerdict.ManualReview; // valor desconhecido → nunca aprova por engano

        var applied = order.ApplyDecision(
            new ComplianceDecision(verdict, Math.Clamp(msg.RiskScore, 0, 100), msg.Rationale,
                                   msg.Citations.ToList(), msg.DecidedBy),
            msg.DecidedAt);

        if (!applied)
        {
            logger.LogInformation("Decisão duplicada ignorada para {PaymentId}", msg.PaymentId);
            return;
        }

        // Se outra thread alterou a ordem ao mesmo tempo, o EF lança
        // DbUpdateConcurrencyException e o retry do MassTransit tenta de novo.
        await db.SaveChangesAsync(context.CancellationToken);
        events.Publish(new PaymentEvent("payment.updated", order.Id, PaymentDto.From(order)));
    }
}

/// <summary>Passos intermediários do agente: alimentam a timeline "ao vivo" da UI.</summary>
public sealed class ComplianceStepConsumer(
    AegisDbContext db,
    PaymentEventsBroadcaster events) : IConsumer<ComplianceStepCompleted>
{
    public async Task Consume(ConsumeContext<ComplianceStepCompleted> context)
    {
        var msg = context.Message;
        var order = await db.PaymentOrders.SingleOrDefaultAsync(p => p.Id == msg.PaymentId, context.CancellationToken);
        if (order is null) return;

        order.RecordComplianceStep(msg.Step, msg.Detail, msg.At);
        await db.SaveChangesAsync(context.CancellationToken);
        events.Publish(new PaymentEvent("payment.step", order.Id, new TimelineDto(msg.Step, msg.Detail, msg.At)));
    }
}
