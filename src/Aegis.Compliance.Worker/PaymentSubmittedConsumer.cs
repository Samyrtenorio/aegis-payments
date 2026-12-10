using Aegis.Compliance.Worker.Agent;
using Aegis.Contracts;
using MassTransit;

namespace Aegis.Compliance.Worker;

/// <summary>
/// Consome PaymentOrderSubmitted, roda o agente e publica a decisão.
///
/// Se este processo cair no meio da análise, a mensagem NÃO recebe ack e o RabbitMQ
/// a reentrega. O agente roda de novo e publica outra decisão; a API ignora a
/// duplicada porque a ordem já saiu de PendingCompliance. Simples e seguro.
/// </summary>
public sealed class PaymentSubmittedConsumer(ComplianceAgent agent, TimeProvider clock) : IConsumer<PaymentOrderSubmitted>
{
    public async Task Consume(ConsumeContext<PaymentOrderSubmitted> context)
    {
        var payment = context.Message;

        Task OnStep(string step, string detail) =>
            context.Publish(new ComplianceStepCompleted(payment.PaymentId, step, detail, clock.GetUtcNow()));

        var decision = await agent.DecideAsync(payment, OnStep, context.CancellationToken);

        await context.Publish(new ComplianceDecisionMade(
            payment.PaymentId, decision.Verdict, decision.RiskScore, decision.Rationale,
            decision.Citations, decision.DecidedBy, clock.GetUtcNow()));
    }
}

/// <summary>
/// Limita quantas análises rodam em paralelo: protege o rate limit / custo do LLM.
/// As demais mensagens esperam na fila (backpressure natural do RabbitMQ).
/// </summary>
public sealed class PaymentSubmittedConsumerDefinition : ConsumerDefinition<PaymentSubmittedConsumer>
{
    public PaymentSubmittedConsumerDefinition() => ConcurrentMessageLimit = 4;
}
