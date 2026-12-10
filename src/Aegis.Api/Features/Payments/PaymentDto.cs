using Aegis.Domain;

namespace Aegis.Api.Features.Payments;

// DTOs de entrada e saída da API. Nunca expomos a entidade de domínio
// diretamente: o contrato HTTP pode evoluir sem quebrar o domínio (e vice-versa).

public sealed record SubmitPaymentRequest(
    decimal Amount,
    string Currency,
    PaymentChannel Channel,
    BeneficiaryDto Beneficiary,
    string Purpose);

public sealed record BeneficiaryDto(string Name, string Country, string AccountNumber, string? BankCode);

public sealed record PaymentDto(
    Guid Id,
    string ClientId,
    decimal Amount,
    string Currency,
    string Channel,
    BeneficiaryDto Beneficiary,
    string Purpose,
    string Status,
    DecisionDto? Decision,
    IReadOnlyList<TimelineDto> Timeline,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static PaymentDto From(PaymentOrder p) => new(
        p.Id, p.ClientId, p.Amount, p.Currency, p.Channel.ToString(),
        new BeneficiaryDto(p.Beneficiary.Name, p.Beneficiary.Country, p.Beneficiary.AccountNumber, p.Beneficiary.BankCode),
        p.Purpose, p.Status.ToString(),
        p.Decision is null ? null : new DecisionDto(
            p.Decision.Verdict.ToString(), p.Decision.RiskScore, p.Decision.Rationale,
            p.Decision.Citations, p.Decision.DecidedBy),
        p.Timeline.OrderBy(t => t.At).Select(t => new TimelineDto(t.Step, t.Detail, t.At)).ToList(),
        p.CreatedAt, p.UpdatedAt);
}

public sealed record DecisionDto(string Verdict, int RiskScore, string Rationale, IReadOnlyList<string> Citations, string DecidedBy);

public sealed record TimelineDto(string Step, string Detail, DateTimeOffset At);

public sealed record ManualReviewRequest(bool Approve, string Analyst, string Note);
