namespace Aegis.Domain;

/// <summary>
/// Aggregate root de uma ordem de pagamento internacional.
///
/// Toda mudança de estado passa por métodos deste objeto: ninguém de fora
/// faz <c>order.Status = ...</c>. Assim a máquina de estados (abaixo) fica
/// protegida num único lugar e é fácil de testar sem banco nem HTTP.
///
///   PendingCompliance ──► Approved
///          │         ├──► Rejected
///          │         └──► ManualReview ──► Approved | Rejected
/// </summary>
public sealed class PaymentOrder
{
    private readonly List<TimelineEntry> _timeline = [];

    public Guid Id { get; private set; }
    public string ClientId { get; private set; } = default!;
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = default!;
    public PaymentChannel Channel { get; private set; }
    public Beneficiary Beneficiary { get; private set; } = default!;
    public string Purpose { get; private set; } = default!;
    public PaymentStatus Status { get; private set; }
    public ComplianceDecision? Decision { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Concorrência otimista. No PostgreSQL é mapeado para a coluna de sistema
    /// <c>xmin</c>, que o próprio banco muda a cada UPDATE.
    /// </summary>
    public uint Version { get; private set; }

    public IReadOnlyList<TimelineEntry> Timeline => _timeline;

    private PaymentOrder() { } // EF Core

    public static PaymentOrder Submit(
        string clientId, decimal amount, string currency, PaymentChannel channel,
        Beneficiary beneficiary, string purpose, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(clientId)) throw new DomainException("ClientId é obrigatório.");
        if (amount <= 0) throw new DomainException("O valor precisa ser maior que zero.");
        if (currency is not { Length: 3 }) throw new DomainException("Moeda deve seguir ISO 4217 (3 letras).");
        if (string.IsNullOrWhiteSpace(purpose)) throw new DomainException("Finalidade do pagamento é obrigatória.");

        var order = new PaymentOrder
        {
            Id = Guid.CreateVersion7(now), // UUID v7: ordenável no tempo, ótimo para índices
            ClientId = clientId,
            Amount = decimal.Round(amount, 2),
            Currency = currency.ToUpperInvariant(),
            Channel = channel,
            Beneficiary = beneficiary,
            Purpose = purpose.Trim(),
            Status = PaymentStatus.PendingCompliance,
            CreatedAt = now,
            UpdatedAt = now,
        };
        order._timeline.Add(new TimelineEntry("submitted", "Ordem recebida e enviada para análise de compliance.", now));
        return order;
    }

    /// <summary>Registra um passo intermediário do agente (retrieval, tool call...).</summary>
    public void RecordComplianceStep(string step, string detail, DateTimeOffset at)
    {
        if (Status != PaymentStatus.PendingCompliance) return; // passos atrasados são ignorados
        _timeline.Add(new TimelineEntry(step, detail, at));
        UpdatedAt = at;
    }

    /// <summary>
    /// Aplica a decisão do agente. É idempotente: se a mesma decisão chegar
    /// duas vezes (entrega at-least-once do RabbitMQ), a segunda é ignorada.
    /// </summary>
    public bool ApplyDecision(ComplianceDecision decision, DateTimeOffset at)
    {
        if (Status != PaymentStatus.PendingCompliance) return false;

        Decision = decision;
        Status = decision.Verdict switch
        {
            ComplianceVerdict.Approved => PaymentStatus.Approved,
            ComplianceVerdict.Rejected => PaymentStatus.Rejected,
            _ => PaymentStatus.ManualReview,
        };
        _timeline.Add(new TimelineEntry("decision", $"Decisão: {decision.Verdict} (risco {decision.RiskScore}/100).", at));
        UpdatedAt = at;
        return true;
    }

    /// <summary>Um analista humano resolve um caso que o agente mandou para revisão.</summary>
    public void ResolveManualReview(bool approve, string analyst, string note, DateTimeOffset at)
    {
        if (Status != PaymentStatus.ManualReview)
            throw new DomainException($"Só é possível revisar ordens em ManualReview (atual: {Status}).");

        Status = approve ? PaymentStatus.Approved : PaymentStatus.Rejected;
        _timeline.Add(new TimelineEntry("manual_review", $"{analyst}: {(approve ? "aprovou" : "rejeitou")}. {note}", at));
        UpdatedAt = at;
    }
}

public enum PaymentChannel { Swift, Clearing, Account }

public enum PaymentStatus { PendingCompliance, Approved, Rejected, ManualReview }

public enum ComplianceVerdict { Approved, Rejected, ManualReview }

public sealed record Beneficiary(string Name, string Country, string AccountNumber, string? BankCode);

public sealed record ComplianceDecision(
    ComplianceVerdict Verdict,
    int RiskScore,
    string Rationale,
    List<string> Citations,
    string DecidedBy);

public sealed record TimelineEntry(string Step, string Detail, DateTimeOffset At);

public sealed class DomainException(string message) : Exception(message);
