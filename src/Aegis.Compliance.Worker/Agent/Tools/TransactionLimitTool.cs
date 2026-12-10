using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aegis.Compliance.Worker.Agent.Tools;

/// <summary>
/// Checa o valor contra o limite de aprovação AUTOMÁTICA de cada canal.
/// Acima do limite a ordem não é rejeitada: vai para revisão humana.
/// Câmbio e limites são valores didáticos e fixos (em produção viriam de um serviço de cotação).
/// </summary>
public sealed class TransactionLimitTool : IComplianceTool
{
    private static readonly Dictionary<string, decimal> UsdRates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["USD"] = 1m, ["EUR"] = 1.08m, ["GBP"] = 1.27m, ["BRL"] = 0.18m, ["JPY"] = 0.0067m, ["CHF"] = 1.12m,
    };

    private static readonly Dictionary<string, decimal> AutoApprovalLimitUsd = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Swift"] = 250_000m,
        ["Clearing"] = 50_000m,
        ["Account"] = 10_000m,
    };

    public string Name => "transaction_limits";
    public string Description => "Converte o valor para USD e compara com o limite de aprovação automática do canal.";
    public bool Mandatory => true;

    public JsonObject Parameters => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["channel"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("Swift", "Clearing", "Account") },
            ["amount"] = new JsonObject { ["type"] = "number" },
            ["currency"] = new JsonObject { ["type"] = "string", ["description"] = "ISO 4217" },
        },
        ["required"] = new JsonArray("channel", "amount", "currency"),
    };

    public Task<ToolOutcome> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var channel = args.GetProperty("channel").GetString() ?? "Swift";
        var amount = args.GetProperty("amount").GetDecimal();
        var currency = args.GetProperty("currency").GetString() ?? "USD";

        if (!UsdRates.TryGetValue(currency, out var rate))
        {
            return Task.FromResult(new ToolOutcome($"Moeda {currency} sem cotação: revisão manual",
                new JsonObject { ["exceedsLimit"] = true, ["reason"] = "unsupported_currency" },
                ForceVerdict: "ManualReview", MinRisk: 50));
        }

        var usd = decimal.Round(amount * rate, 2);
        var limit = AutoApprovalLimitUsd.GetValueOrDefault(channel, 10_000m);
        var exceeds = usd > limit;

        var json = new JsonObject
        {
            ["amountUsd"] = usd,
            ["channel"] = channel,
            ["autoApprovalLimitUsd"] = limit,
            ["exceedsLimit"] = exceeds,
        };

        return Task.FromResult(exceeds
            ? new ToolOutcome($"US$ {usd:N0} acima do limite automático do canal {channel} (US$ {limit:N0})", json,
                ForceVerdict: "ManualReview", MinRisk: 60)
            : new ToolOutcome($"US$ {usd:N0} dentro do limite do canal {channel} (US$ {limit:N0})", json));
    }
}
