using Aegis.Domain;
using Xunit;

namespace Aegis.Domain.Tests;

public class PaymentOrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static PaymentOrder NewOrder(decimal amount = 1500m) => PaymentOrder.Submit(
        "client-1", amount, "usd", PaymentChannel.Swift,
        new Beneficiary("Maria Silva", "PT", "PT50000201231234567890154", "BCPIPTPL"),
        "Pagamento de fornecedor", Now);

    [Fact]
    public void Submit_creates_order_pending_compliance_with_normalized_currency()
    {
        var order = NewOrder();

        Assert.Equal(PaymentStatus.PendingCompliance, order.Status);
        Assert.Equal("USD", order.Currency);
        Assert.Single(order.Timeline);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void Submit_rejects_non_positive_amounts(decimal amount) =>
        Assert.Throws<DomainException>(() => NewOrder(amount));

    [Fact]
    public void ApplyDecision_is_idempotent_second_delivery_is_ignored()
    {
        var order = NewOrder();
        var decision = new ComplianceDecision(ComplianceVerdict.Approved, 10, "ok", ["politica#x"], "agent:fake");

        Assert.True(order.ApplyDecision(decision, Now));
        Assert.False(order.ApplyDecision(decision, Now.AddSeconds(1))); // reentrega do broker

        Assert.Equal(PaymentStatus.Approved, order.Status);
        Assert.Equal(2, order.Timeline.Count); // submitted + decision, sem duplicar
    }

    [Fact]
    public void Late_steps_after_decision_are_ignored()
    {
        var order = NewOrder();
        order.ApplyDecision(new ComplianceDecision(ComplianceVerdict.Rejected, 97, "sanção", [], "rule"), Now);

        order.RecordComplianceStep("tool:x", "chegou atrasado", Now.AddSeconds(2));

        Assert.Equal(2, order.Timeline.Count);
    }

    [Fact]
    public void Manual_review_only_allowed_from_ManualReview_state()
    {
        var order = NewOrder();
        Assert.Throws<DomainException>(() => order.ResolveManualReview(true, "ana", "ok", Now));

        order.ApplyDecision(new ComplianceDecision(ComplianceVerdict.ManualReview, 70, "limite", [], "rule"), Now);
        order.ResolveManualReview(true, "ana", "documentação conferida", Now.AddMinutes(5));

        Assert.Equal(PaymentStatus.Approved, order.Status);
    }
}
