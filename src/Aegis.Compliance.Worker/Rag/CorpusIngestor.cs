using System.Text;

namespace Aegis.Compliance.Worker.Rag;

/// <summary>
/// Indexa a pasta /corpus (políticas de compliance em Markdown) na subida do serviço.
///
/// Estratégia de chunking: quebra por seção "## " e, se a seção for grande,
/// em janelas de ~700 caracteres com 120 de sobreposição. Por quê?
///  - Seções são unidades de sentido: o trecho recuperado faz sentido sozinho.
///  - A sobreposição evita cortar uma regra no meio e perder o contexto.
///  - Trechos pequenos = contexto mais preciso e mais barato no prompt do LLM.
/// </summary>
public sealed class CorpusIngestor(RegulationStore store, IHostEnvironment env, ILogger<CorpusIngestor> logger)
    : BackgroundService
{
    private const int MaxChunk = 700;
    private const int Overlap = 120;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await store.EnsureIndexAsync();
                break;
            }
            catch (Exception ex) when (attempt < 15 && ex is not OperationCanceledException)
            {
                logger.LogWarning("Redis indisponível ({Attempt}/15): {Message}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }

        var dir = Path.Combine(env.ContentRootPath, "corpus");
        var total = 0;
        foreach (var file in Directory.EnumerateFiles(dir, "*.md"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var position = 0;
            foreach (var (section, text) in Chunk(await File.ReadAllTextAsync(file, ct)))
            {
                await store.UpsertAsync($"{name}#{section}", position++, text, ct);
                total++;
            }
        }
        logger.LogInformation("Corpus indexado: {Total} trechos", total);
    }

    internal static IEnumerable<(string Section, string Text)> Chunk(string markdown)
    {
        var sections = markdown.Split("\n## ", StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in sections.Skip(1)) // o primeiro bloco é o título/introdução
        {
            var lines = raw.Split('\n', 2);
            var title = lines[0].Trim();
            var body = lines.Length > 1 ? lines[1].Trim() : "";
            var slug = Slug(title);

            if (body.Length <= MaxChunk)
            {
                yield return (slug, $"{title}\n{body}");
                continue;
            }
            for (var start = 0; start < body.Length; start += MaxChunk - Overlap)
            {
                var len = Math.Min(MaxChunk, body.Length - start);
                yield return (slug, $"{title}\n{body.Substring(start, len)}");
                if (start + len >= body.Length) break;
            }
        }
    }

    private static string Slug(string title)
    {
        var sb = new StringBuilder();
        foreach (var c in title.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(c);
            else if (c is ' ' or '-' && sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        return sb.ToString().Trim('-');
    }
}
