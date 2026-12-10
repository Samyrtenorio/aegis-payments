using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aegis.Compliance.Worker.Agent.Tools;
using Aegis.Compliance.Worker.Llm;
using Aegis.Compliance.Worker.Rag;
using Aegis.Contracts;

namespace Aegis.Compliance.Worker.Agent;

public sealed record AgentDecision(string Verdict, int RiskScore, string Rationale, IReadOnlyList<string> Citations, string DecidedBy);

/// <summary>
/// Agente de compliance. Fluxo:
///
///   1. RETRIEVE  → busca no Redis os trechos da política mais parecidos com a ordem (RAG)
///   2. REASON    → envia ordem + trechos ao LLM, oferecendo tools (function calling)
///   3. ACT       → executa as tools que o LLM pedir e devolve os resultados (loop limitado)
///   4. ENFORCE   → roda tools obrigatórias que o LLM não chamou
///   5. GUARDRAIL → regras duras prevalecem sobre a opinião do LLM
///   6. VALIDATE  → JSON inválido, veredito desconhecido ou erro ⇒ ManualReview (fail-safe)
///
/// Princípio: "o LLM recomenda, as regras decidem". Um modelo de linguagem pode
/// alucinar; uma regra de sanção não pode ser ignorada por causa disso.
/// </summary>
public sealed class ComplianceAgent(
    ILlmClient llm,
    RegulationStore store,
    IEnumerable<IComplianceTool> tools,
    ILogger<ComplianceAgent> logger)
{
    private const int MaxIterations = 4; // evita loop infinito de tool calls (e custo infinito)
    private const int TopK = 4;
    private static readonly string[] ValidVerdicts = ["Approved", "Rejected", "ManualReview"];

    private const string SystemPrompt = """
        Você é um agente de compliance de pagamentos internacionais de um banco.
        Analise a ordem usando APENAS os trechos de política fornecidos e os resultados das tools.
        Regras:
        - Sempre chame sanctions_screening e transaction_limits antes de decidir.
        - Nunca aprove se houver correspondência em sanções.
        - Em caso de dúvida, use ManualReview. Não invente políticas.
        - Cite as fontes exatamente como aparecem em [fonte: ...].
        Responda SOMENTE com JSON:
        {"verdict":"Approved|Rejected|ManualReview","riskScore":0-100,"rationale":"...","citations":["..."]}
        """;

    public async Task<AgentDecision> DecideAsync(
        PaymentOrderSubmitted payment,
        Func<string, string, Task> onStep,
        CancellationToken ct)
    {
        try
        {
            return await RunAsync(payment, onStep, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail-safe: qualquer falha (LLM fora do ar, timeout, JSON quebrado) NUNCA aprova.
            logger.LogError(ex, "Agente falhou para {PaymentId}; enviando para revisão manual", payment.PaymentId);
            await onStep("fallback", "Falha no agente: ordem enviada para revisão humana por segurança.");
            return new AgentDecision("ManualReview", 50,
                "O agente automático não conseguiu concluir a análise; revisão humana necessária.", [], "fallback:error");
        }
    }

    private async Task<AgentDecision> RunAsync(PaymentOrderSubmitted p, Func<string, string, Task> onStep, CancellationToken ct)
    {
        // 1. RETRIEVE
        var query = $"pagamento {p.Channel} {p.Amount} {p.Currency} para {p.BeneficiaryCountry}. Finalidade: {p.Purpose}";
        var chunks = await store.SearchAsync(query, TopK, ct);
        await onStep("retrieval", $"RAG: {chunks.Count} trechos de política recuperados ({string.Join(", ", chunks.Select(c => c.Source).Distinct())})");

        var context = new StringBuilder();
        foreach (var c in chunks)
            context.AppendLine($"[fonte: {c.Source}]").AppendLine(c.Text).AppendLine();

        var paymentJson = JsonSerializer.Serialize(new
        {
            paymentId = p.PaymentId, amount = p.Amount, currency = p.Currency, channel = p.Channel,
            beneficiaryName = p.BeneficiaryName, beneficiaryCountry = p.BeneficiaryCountry, purpose = p.Purpose,
        });

        var messages = new List<ChatMessage>
        {
            ChatMessage.System(SystemPrompt),
            ChatMessage.User($"POLÍTICAS RELEVANTES:\n{context}\nORDEM A ANALISAR:\nPAYMENT_JSON: {paymentJson}\n"),
        };

        var toolDefs = tools.Select(t => new ToolDefinition(t.Name, t.Description, t.Parameters)).ToList();
        var outcomes = new Dictionary<string, ToolOutcome>();
        string? finalAnswer = null;

        // 2 + 3. REASON / ACT
        for (var i = 0; i < MaxIterations && finalAnswer is null; i++)
        {
            await onStep("llm", $"Consultando o modelo {llm.ModelName} (rodada {i + 1})");
            var result = await llm.ChatAsync(messages, outcomes.Count == tools.Count() ? [] : toolDefs, ct);

            if (!result.WantsTools)
            {
                finalAnswer = result.Content;
                break;
            }

            messages.Add(new ChatMessage("assistant", result.Content, result.ToolCalls));
            foreach (var call in result.ToolCalls)
            {
                var tool = tools.FirstOrDefault(t => t.Name == call.Name);
                if (tool is null)
                {
                    // O LLM pediu uma tool que não existe (alucinação). Avisamos e seguimos.
                    messages.Add(ChatMessage.Tool(call.Id, """{"error":"tool desconhecida"}"""));
                    continue;
                }
                using var args = JsonDocument.Parse(call.ArgumentsJson);
                var outcome = await tool.ExecuteAsync(args.RootElement, ct);
                outcomes[tool.Name] = outcome;
                await onStep($"tool:{tool.Name}", outcome.Summary);
                messages.Add(ChatMessage.Tool(call.Id, outcome.Json.ToJsonString()));
            }
        }

        // 4. ENFORCE: tools obrigatórias que o LLM não chamou são executadas mesmo assim.
        foreach (var tool in tools.Where(t => t.Mandatory && !outcomes.ContainsKey(t.Name)))
        {
            var args = tool.Name == "sanctions_screening"
                ? new JsonObject { ["name"] = p.BeneficiaryName, ["country"] = p.BeneficiaryCountry }
                : new JsonObject { ["channel"] = p.Channel, ["amount"] = p.Amount, ["currency"] = p.Currency };
            using var doc = JsonDocument.Parse(args.ToJsonString());
            var outcome = await tool.ExecuteAsync(doc.RootElement, ct);
            outcomes[tool.Name] = outcome;
            await onStep($"tool:{tool.Name}", $"(obrigatória) {outcome.Summary}");
        }

        // 6. VALIDATE
        var decision = Parse(finalAnswer, chunks);

        // 5. GUARDRAIL: regras duras vencem o LLM.
        var forced = outcomes.Values
            .Where(o => o.ForceVerdict is not null)
            .OrderBy(o => o.ForceVerdict == "Rejected" ? 0 : 1) // Rejected tem prioridade sobre ManualReview
            .FirstOrDefault();

        if (forced is not null && decision.Verdict != forced.ForceVerdict && decision.Verdict != "Rejected")
        {
            await onStep("guardrail", $"Regra determinística sobrepôs o modelo: {decision.Verdict} → {forced.ForceVerdict}");
            decision = decision with
            {
                Verdict = forced.ForceVerdict!,
                RiskScore = Math.Max(decision.RiskScore, forced.MinRisk),
                Rationale = $"{forced.Summary}. {decision.Rationale}",
                DecidedBy = $"rule+agent:{llm.ModelName}",
            };
        }

        return decision with { RiskScore = Math.Max(decision.RiskScore, outcomes.Values.Select(o => o.MinRisk).DefaultIfEmpty(0).Max()) };
    }

    private AgentDecision Parse(string? answer, IReadOnlyList<RetrievedChunk> chunks)
    {
        if (string.IsNullOrWhiteSpace(answer))
            return new("ManualReview", 50, "O modelo não produziu uma decisão.", [], "fallback:empty");

        // Modelos às vezes envolvem o JSON em texto ou ```json```; pegamos do primeiro { ao último }.
        var start = answer.IndexOf('{');
        var end = answer.LastIndexOf('}');
        if (start < 0 || end <= start)
            return new("ManualReview", 50, "Resposta do modelo fora do formato JSON esperado.", [], "fallback:invalid-json");

        try
        {
            var node = JsonNode.Parse(answer[start..(end + 1)])!;
            var verdict = node["verdict"]?.GetValue<string>() ?? "";
            if (!ValidVerdicts.Contains(verdict))
                return new("ManualReview", 50, $"Veredito inválido do modelo: '{verdict}'.", [], "fallback:invalid-verdict");

            // Só aceitamos citações que realmente estavam no contexto (anti-alucinação de fonte).
            var allowed = chunks.Select(c => c.Source).ToHashSet();
            var citations = node["citations"]?.AsArray()
                .Select(c => c?.GetValue<string>() ?? "")
                .Where(allowed.Contains)
                .ToList() ?? [];

            return new AgentDecision(
                verdict,
                Math.Clamp(node["riskScore"]?.GetValue<int>() ?? 50, 0, 100),
                node["rationale"]?.GetValue<string>() ?? "",
                citations,
                $"agent:{llm.ModelName}");
        }
        catch (JsonException)
        {
            return new("ManualReview", 50, "JSON inválido retornado pelo modelo.", [], "fallback:invalid-json");
        }
    }
}
