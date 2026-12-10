using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aegis.Compliance.Worker.Agent.Tools;

/// <summary>
/// Uma "tool" é uma função que o LLM pode pedir para executar.
/// O LLM NÃO executa nada: ele só devolve "quero chamar X com estes argumentos".
/// Quem executa é o nosso código, com nossas validações e permissões.
/// </summary>
public interface IComplianceTool
{
    string Name { get; }
    string Description { get; }
    JsonObject Parameters { get; }

    /// <summary>Tools obrigatórias rodam mesmo se o LLM "esquecer" de chamá-las.</summary>
    bool Mandatory { get; }

    Task<ToolOutcome> ExecuteAsync(JsonElement arguments, CancellationToken ct);
}

/// <summary>Resultado de uma tool.</summary>
/// <param name="Summary">Frase curta para a timeline da UI.</param>
/// <param name="Json">O que volta para o LLM ler.</param>
/// <param name="ForceVerdict">Se preenchido, é uma regra dura: o LLM não pode contrariar.</param>
public sealed record ToolOutcome(string Summary, JsonObject Json, string? ForceVerdict = null, int MinRisk = 0);
