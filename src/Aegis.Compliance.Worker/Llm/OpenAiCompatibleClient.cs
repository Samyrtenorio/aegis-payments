using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Aegis.Compliance.Worker.Llm;

/// <summary>
/// Cliente HTTP para qualquer API compatível com OpenAI (/chat/completions e /embeddings).
/// Funciona com OpenAI, Azure OpenAI (endpoint compatível), Ollama e LM Studio.
///
/// Escrito com HttpClient + System.Text.Json de propósito: dá para ver exatamente o
/// que vai no fio (o formato de function calling), o que ajuda a explicar como LLMs
/// chamam tools "por baixo dos panos".
/// </summary>
public sealed class OpenAiCompatibleClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly LlmOptions _options;

    public OpenAiCompatibleClient(HttpClient http, IOptions<LlmOptions> options)
    {
        _options = options.Value;
        _http = http;
        _http.BaseAddress = new Uri(_options.BaseUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromSeconds(_options.TimeoutSeconds);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
    }

    public string ModelName => _options.ChatModel;
    public int EmbeddingDimensions => _options.EmbeddingDimensions;

    public async Task<float[]> EmbedAsync(string text, CancellationToken ct)
    {
        var body = new JsonObject { ["model"] = _options.EmbeddingModel, ["input"] = text };
        using var res = await _http.PostAsJsonAsync("embeddings", body, ct);
        res.EnsureSuccessStatusCode();
        var json = await res.Content.ReadFromJsonAsync<JsonObject>(ct);
        return json!["data"]![0]!["embedding"]!.AsArray().Select(n => n!.GetValue<float>()).ToArray();
    }

    public async Task<ChatResult> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = _options.ChatModel,
            ["temperature"] = 0, // decisões de compliance: queremos o mais determinístico possível
            ["messages"] = new JsonArray(messages.Select(ToJson).ToArray()),
        };
        if (tools.Count > 0)
        {
            body["tools"] = new JsonArray(tools.Select(t => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = t.Parameters.DeepClone(),
                },
            }).ToArray());
        }
        else
        {
            body["response_format"] = new JsonObject { ["type"] = "json_object" };
        }

        using var res = await _http.PostAsJsonAsync("chat/completions", body, ct);
        res.EnsureSuccessStatusCode();
        var json = await res.Content.ReadFromJsonAsync<JsonObject>(ct);
        var msg = json!["choices"]![0]!["message"]!;

        var calls = msg["tool_calls"]?.AsArray().Select(c => new ToolCall(
            c!["id"]!.GetValue<string>(),
            c["function"]!["name"]!.GetValue<string>(),
            c["function"]!["arguments"]!.GetValue<string>())).ToList() ?? [];

        return new ChatResult(msg["content"]?.GetValue<string>(), calls);
    }

    private static JsonNode ToJson(ChatMessage m)
    {
        var node = new JsonObject { ["role"] = m.Role, ["content"] = m.Content };
        if (m.ToolCallId is not null) node["tool_call_id"] = m.ToolCallId;
        if (m.ToolCalls is { Count: > 0 })
        {
            node["tool_calls"] = new JsonArray(m.ToolCalls.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.ArgumentsJson },
            }).ToArray());
        }
        return node;
    }
}
