namespace Aegis.Contracts;

// Eventos são escritos no passado: descrevem algo que JÁ aconteceu.
// O MassTransit cria uma exchange no RabbitMQ para cada tipo de mensagem.

/// <summary>Publicado pela Payments API (via Outbox) quando uma ordem é criada.</summary>
public sealed record PaymentOrderSubmitted(
    Guid PaymentId,
    string ClientId,
    decimal Amount,
    string Currency,
    string Channel,
    string BeneficiaryName,
    string BeneficiaryCountry,
    string Purpose,
    DateTimeOffset SubmittedAt);

/// <summary>Publicado pelo Compliance Worker a cada passo do agente (para a UI em tempo real).</summary>
public sealed record ComplianceStepCompleted(
    Guid PaymentId,
    string Step,
    string Detail,
    DateTimeOffset At);

/// <summary>Publicado pelo Compliance Worker com a decisão final.</summary>
public sealed record ComplianceDecisionMade(
    Guid PaymentId,
    string Verdict,          // Approved | Rejected | ManualReview
    int RiskScore,           // 0..100
    string Rationale,
    IReadOnlyList<string> Citations,
    string DecidedBy,        // ex: "agent:gpt-4o-mini" ou "rule:sanctions"
    DateTimeOffset DecidedAt);
