using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aegis.Compliance.Worker.Llm;

/// <summary>
/// "LLM" determinístico para rodar o projeto sem chave de API, em CI e em demos.
///
/// - Embeddings: feature hashing (bag of words → vetor de 384 posições, normalizado).
///   Não entende sinônimos como um modelo real, mas palavras em comum aproximam
///   os vetores, o que basta para o RAG achar o trecho certo da política.
/// - Chat: imita o protocolo de function calling. Na 1ª rodada pede as tools;
///   depois que recebe os resultados, devolve a decisão em JSON citando as fontes
///   que estavam no contexto.
///
/// O agente não sabe que está falando com um fake: ele usa exatamente o mesmo
/// fluxo que usaria com o GPT ou o Llama. É isso que torna o agente testável.
/// </summary>
public sealed partial class FakeLlmClient : ILlmClient
{
    private const int Dims = 384;
    public string ModelName => "fake-deterministic";
    public int EmbeddingDimensions => Dims;

    public Task<float[]> EmbedAsync(string text, CancellationToken ct)
    {
        var vec = new float[Dims];
        foreach (var token in Tokenize(text))
        {
            var h = StableHash(token);
            vec[(int)(h % Dims)] += (h & 1) == 0 ? 1f : -1f; // sinal reduz colisões
        }
        var norm = MathF.Sqrt(vec.Sum(v => v * v));
        if (norm > 0) for (var i = 0; i < Dims; i++) vec[i] /= norm;
        return Task.FromResult(vec);
    }

    public Task<ChatResult> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken ct)
    {
        var toolResults = messages.Where(m => m.Role == "tool").Select(m => JsonNode.Parse(m.Content!)!).ToList();
        var userPrompt = messages.Last(m => m.Role == "user").Content ?? "";

        // Rodada 1: ainda não chamou tools → pede as duas.
        if (toolResults.Count == 0 && tools.Count > 0)
        {
            var payment = JsonNode.Parse(PaymentJson().Match(userPrompt).Groups[1].Value)!;
            return Task.FromResult(new ChatResult(null,
            [
                new ToolCall("call_1", "sanctions_screening", new JsonObject
                {
                    ["name"] = payment["beneficiaryName"]!.GetValue<string>(),
                    ["country"] = payment["beneficiaryCountry"]!.GetValue<string>(),
                }.ToJsonString()),
                new ToolCall("call_2", "transaction_limits", new JsonObject
                {
                    ["channel"] = payment["channel"]!.GetValue<string>(),
                    ["amount"] = payment["amount"]!.GetValue<decimal>(),
                    ["currency"] = payment["currency"]!.GetValue<string>(),
                }.ToJsonString()),
            ]));
        }

        // Rodada 2: raciocina sobre os resultados das tools + contexto recuperado.
        var hit = toolResults.Any(r => r["match"]?.GetValue<bool>() == true);
        var highRisk = toolResults.Any(r => r["highRiskJurisdiction"]?.GetValue<bool>() == true);
        var overLimit = toolResults.Any(r => r["exceedsLimit"]?.GetValue<bool>() == true);
        var purpose = JsonNode.Parse(PaymentJson().Match(userPrompt).Groups[1].Value)?["purpose"]?.GetValue<string>() ?? "";
        var sensitivePurpose = SensitivePurpose().IsMatch(purpose);
        var sources = SourceTag().Matches(userPrompt).Select(m => m.Groups[1].Value).Distinct().Take(3).ToList();

        var (verdict, risk, why) = (hit, highRisk, overLimit, sensitivePurpose) switch
        {
            (true, _, _, _) => ("Rejected", 97, "Beneficiário com correspondência na lista de sanções. A política proíbe o processamento."),
            (_, true, _, _) => ("ManualReview", 82, "Jurisdição classificada como alto risco: exige diligência reforçada (EDD) por um analista."),
            (_, _, true, _) => ("ManualReview", 68, "Valor acima do limite automático do canal: exige aprovação humana."),
            (_, _, _, true) => ("ManualReview", 55, "Finalidade sensível (ex.: cripto, jogos) exige documentação adicional."),
            _ => ("Approved", 12, "Sem correspondência em sanções, jurisdição regular, valor dentro do limite e finalidade comum."),
        };

        var decision = new JsonObject
        {
            ["verdict"] = verdict,
            ["riskScore"] = risk,
            ["rationale"] = why,
            ["citations"] = new JsonArray(sources.Select(s => (JsonNode)s).ToArray()),
        };
        return Task.FromResult(new ChatResult(decision.ToJsonString(), []));
    }

    private static IEnumerable<string> Tokenize(string text)
    {
        var normalized = new string(text.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray())
            .ToLowerInvariant();
        return Word().Matches(normalized).Select(m => m.Value).Where(w => w.Length > 2);
    }

    /// <summary>FNV-1a: hash estável entre execuções (string.GetHashCode muda a cada processo).</summary>
    private static uint StableHash(string s)
    {
        var h = 2166136261u;
        foreach (var c in s) { h ^= c; h *= 16777619u; }
        return h;
    }

    [GeneratedRegex(@"PAYMENT_JSON:\s*(\{.*?\})\s*$", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex PaymentJson();
    [GeneratedRegex(@"\[fonte:\s*([^\]]+)\]")]
    private static partial Regex SourceTag();
    [GeneratedRegex(@"\b(cripto|crypto|bitcoin|aposta|jogo|gambling|casino)\w*", RegexOptions.IgnoreCase)]
    private static partial Regex SensitivePurpose();
    [GeneratedRegex(@"[a-z0-9]+")]
    private static partial Regex Word();
}
