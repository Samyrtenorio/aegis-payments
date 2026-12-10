using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aegis.Compliance.Worker.Agent.Tools;

/// <summary>
/// Triagem contra lista de sanções com correspondência APROXIMADA de nomes.
/// "ACME Shel Holding" precisa bater com "ACME Shell Holdings": por isso usamos
/// similaridade de Levenshtein normalizada em vez de igualdade exata.
///
/// ATENÇÃO: a lista abaixo é FICTÍCIA e serve só para demonstração.
/// Em produção a lista vem de fontes oficiais (OFAC, ONU, UE, COAF) e é atualizada diariamente.
/// </summary>
public sealed class SanctionsScreeningTool : IComplianceTool
{
    private const double MatchThreshold = 0.85;

    private static readonly string[] SanctionedEntities =
    [
        "ACME Shell Holdings",
        "Northwind Black Trading",
        "Ivan Petrovsky Demo",
        "Golden Lotus Exchange",
    ];

    /// <summary>Exemplo didático de jurisdições de alto risco (códigos ISO). Mantenha alinhado à fonte oficial (GAFI/FATF).</summary>
    private static readonly HashSet<string> HighRiskCountries = ["KP", "IR", "MM"];

    public string Name => "sanctions_screening";
    public string Description => "Verifica se o beneficiário está em listas de sanções e se o país é de alto risco.";
    public bool Mandatory => true;

    public JsonObject Parameters => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["name"] = new JsonObject { ["type"] = "string", ["description"] = "Nome do beneficiário" },
            ["country"] = new JsonObject { ["type"] = "string", ["description"] = "País do beneficiário (ISO 3166 alfa-2)" },
        },
        ["required"] = new JsonArray("name", "country"),
    };

    public Task<ToolOutcome> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var name = args.GetProperty("name").GetString() ?? "";
        var country = (args.GetProperty("country").GetString() ?? "").ToUpperInvariant();

        var best = SanctionedEntities
            .Select(e => (Entity: e, Score: Similarity(Normalize(name), Normalize(e))))
            .MaxBy(x => x.Score);

        var match = best.Score >= MatchThreshold;
        var highRisk = HighRiskCountries.Contains(country);

        var json = new JsonObject
        {
            ["match"] = match,
            ["matchedEntity"] = match ? best.Entity : null,
            ["similarity"] = Math.Round(best.Score, 3),
            ["highRiskJurisdiction"] = highRisk,
        };

        if (match)
            return Task.FromResult(new ToolOutcome(
                $"⚠ Correspondência com lista de sanções: \"{best.Entity}\" ({best.Score:P0})", json,
                ForceVerdict: "Rejected", MinRisk: 95));

        return Task.FromResult(highRisk
            ? new ToolOutcome($"Jurisdição de alto risco: {country}", json, ForceVerdict: "ManualReview", MinRisk: 75)
            : new ToolOutcome($"Sem correspondência em sanções (maior similaridade {best.Score:P0})", json));
    }

    private static string Normalize(string s) =>
        new string(s.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .Where(c => char.IsLetterOrDigit(c) || c == ' ')
            .ToArray()).ToLowerInvariant().Trim();

    /// <summary>1 - (distância de Levenshtein / tamanho do maior texto). 1.0 = idêntico.</summary>
    internal static double Similarity(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0) return 1;
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                                   d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return 1.0 - (double)d[a.Length, b.Length] / Math.Max(a.Length, b.Length);
    }
}
