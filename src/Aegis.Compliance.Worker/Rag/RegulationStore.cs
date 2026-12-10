using System.Runtime.InteropServices;
using Aegis.Compliance.Worker.Llm;
using NRedisStack;
using NRedisStack.RedisStackCommands;
using NRedisStack.Search;
using NRedisStack.Search.Literals.Enums;
using StackExchange.Redis;

namespace Aegis.Compliance.Worker.Rag;

public sealed record RetrievedChunk(string Source, string Text, double Distance);

/// <summary>
/// Banco vetorial sobre Redis (módulo Query Engine / RediSearch).
///
/// Cada trecho da política vira um HASH:  reg:{dims}:{arquivo}:{n}
///   text      → o texto do trecho
///   source    → arquivo#seção (vira a "citação" na decisão)
///   embedding → vetor float32 em bytes
///
/// O índice usa HNSW + distância cosseno: busca aproximada de vizinhos em
/// tempo sub-linear, que é o padrão para RAG com milhares/milhões de trechos.
/// O nome do índice inclui a dimensão do vetor: trocar de modelo de embedding
/// (384 → 1536) cria um índice novo em vez de misturar vetores incompatíveis.
/// </summary>
public sealed class RegulationStore(IConnectionMultiplexer redis, ILlmClient llm, ILogger<RegulationStore> logger)
{
    private string IndexName => $"idx:regulations:{llm.EmbeddingDimensions}";
    private string KeyPrefix => $"reg:{llm.EmbeddingDimensions}:";

    public async Task EnsureIndexAsync()
    {
        var ft = redis.GetDatabase().FT();
        try
        {
            await ft.InfoAsync(IndexName);
        }
        catch (RedisServerException)
        {
            logger.LogInformation("Criando índice vetorial {Index}", IndexName);
            await ft.CreateAsync(IndexName,
                new FTCreateParams().On(IndexDataType.HASH).Prefix(KeyPrefix),
                new Schema()
                    .AddTextField("text")
                    .AddTagField("source")
                    .AddVectorField("embedding", Schema.VectorField.VectorAlgo.HNSW, new Dictionary<string, object>
                    {
                        ["TYPE"] = "FLOAT32",
                        ["DIM"] = llm.EmbeddingDimensions,
                        ["DISTANCE_METRIC"] = "COSINE",
                    }));
        }
    }

    /// <summary>Idempotente: a chave é determinística, então reindexar sobrescreve em vez de duplicar.</summary>
    public async Task UpsertAsync(string source, int position, string text, CancellationToken ct)
    {
        var vector = await llm.EmbedAsync(text, ct);
        await redis.GetDatabase().HashSetAsync($"{KeyPrefix}{source}:{position}",
        [
            new HashEntry("text", text),
            new HashEntry("source", source),
            new HashEntry("embedding", ToBytes(vector)),
        ]);
    }

    public async Task<IReadOnlyList<RetrievedChunk>> SearchAsync(string query, int k, CancellationToken ct)
    {
        var vector = await llm.EmbedAsync(query, ct);
        var q = new Query($"*=>[KNN {k} @embedding $vec AS distance]")
            .AddParam("vec", ToBytes(vector))
            .SetSortBy("distance")
            .ReturnFields("text", "source", "distance")
            .Limit(0, k)
            .Dialect(2); // DIALECT 2 é obrigatório para queries vetoriais com parâmetros

        var result = await redis.GetDatabase().FT().SearchAsync(IndexName, q);
        return result.Documents
            .Select(d => new RetrievedChunk(
                d["source"].ToString(),
                d["text"].ToString(),
                double.TryParse(d["distance"].ToString(), System.Globalization.CultureInfo.InvariantCulture, out var dist) ? dist : 1))
            .ToList();
    }

    private static byte[] ToBytes(float[] vector) => MemoryMarshal.AsBytes(vector.AsSpan()).ToArray();
}
