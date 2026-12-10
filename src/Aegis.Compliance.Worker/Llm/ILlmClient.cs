using System.Text.Json.Nodes;

namespace Aegis.Compliance.Worker.Llm;

/// <summary>
/// Abstração mínima do que o agente precisa de um LLM: embeddings + chat com tools.
///
/// Por que não usar o SDK de um fornecedor direto no agente?
///  - Troca de provedor (OpenAI, Azure, Ollama local) vira configuração, não código.
///  - Testes e demo rodam com <see cref="FakeLlmClient"/>, sem chave e sem custo.
///  - O agente fica testável: dá para simular qualquer resposta do modelo.
/// </summary>
public interface ILlmClient
{
    string ModelName { get; }
    int EmbeddingDimensions { get; }
    Task<float[]> EmbedAsync(string text, CancellationToken ct);
    Task<ChatResult> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken ct);
}

public sealed record ChatMessage(
    string Role,                              // system | user | assistant | tool
    string? Content,
    IReadOnlyList<ToolCall>? ToolCalls = null, // quando o assistant pede tools
    string? ToolCallId = null)                 // quando a mensagem é o resultado de uma tool
{
    public static ChatMessage System(string text) => new("system", text);
    public static ChatMessage User(string text) => new("user", text);
    public static ChatMessage Tool(string callId, string json) => new("tool", json, ToolCallId: callId);
}

public sealed record ToolCall(string Id, string Name, string ArgumentsJson);

/// <summary>Descrição de uma tool no formato JSON Schema (padrão de function calling).</summary>
public sealed record ToolDefinition(string Name, string Description, JsonObject Parameters);

public sealed record ChatResult(string? Content, IReadOnlyList<ToolCall> ToolCalls)
{
    public bool WantsTools => ToolCalls.Count > 0;
}

public sealed class LlmOptions
{
    public string Provider { get; set; } = "Fake";
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    public string ApiKey { get; set; } = "";
    public string ChatModel { get; set; } = "gpt-4o-mini";
    public string EmbeddingModel { get; set; } = "text-embedding-3-small";
    public int EmbeddingDimensions { get; set; } = 1536;
    public int TimeoutSeconds { get; set; } = 60;
}
