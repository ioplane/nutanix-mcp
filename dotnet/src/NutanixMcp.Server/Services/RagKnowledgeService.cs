using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using NutanixMcp.Core.Math;
using NutanixMcp.Core.Models;
using NutanixMcp.Core.Retrieval;
using NutanixMcp.Server.Mcp;

namespace NutanixMcp.Server.Services;

/// <summary>
/// Production Nutanix RAG knowledge service backed by PostgreSQL 18.7 + pgvector halfvec(512)
/// and the central shared OpenVINO IR FP16 embedder service.
/// </summary>
public sealed class RagKnowledgeService : IRagKnowledgeService, IAsyncDisposable
{
    public const int MaxQueryLength = 4_000;
    public const int MinTopK = 1;
    public const int MaxTopK = 50;

    private static readonly string[] SupportedProtocols =
    [
        "MCP (stdio + Streamable HTTP /mcp): 7 Tools, 5 Resource Templates, 3 Prompts",
        "A2A v1.0 (/.well-known/agent-card.json + JSON-RPC 2.0 /a2a/v1)",
        "llms.txt (/llms.txt)",
        "OpenAPI 3.2 (/openapi/v1.json) + REST (/api/v1/*)",
    ];

    private readonly ServerOptions _options;
    private readonly PostgresRagRepository _repository;
    private readonly HttpEmbeddingClient _embedder;
    private readonly QueryEmbeddingCache _cache = new(capacity: 256);
    private readonly DateTimeOffset _startedAtUtc;

    private RagKnowledgeService(
        ServerOptions options,
        PostgresRagRepository repository,
        HttpEmbeddingClient embedder,
        TimeProvider? timeProvider = null)
    {
        _options = options;
        _repository = repository;
        _embedder = embedder;
        _startedAtUtc = (timeProvider ?? TimeProvider.System).GetUtcNow();
    }

    public static RagKnowledgeService Initialize(ServerOptions options, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        HttpEmbeddingClient embedder = new(options.EmbedderUri, options.Dimension, options.ModelId);
        try
        {
            PostgresRagRepository repo = new(options.PostgresConnection);
            return new RagKnowledgeService(options, repo, embedder, timeProvider);
        }
        catch
        {
            embedder.Dispose();
            throw;
        }
    }

    public async Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            throw new ArgumentException("Query must not be empty or whitespace.", nameof(request));
        }

        string trimmed = request.Query.Trim();
        if (trimmed.Length > MaxQueryLength)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"Query exceeds maximum allowed length of {MaxQueryLength} characters."),
                nameof(request));
        }

        int topK = System.Math.Clamp(request.TopK, MinTopK, MaxTopK);
        int efSearch = System.Math.Clamp(request.EfSearch, 16, 400);
        string expanded = QueryExpander.Expand(trimmed);
        string prefixed = string.Concat(_options.QueryPrefix, expanded);

        long tEmb = Stopwatch.GetTimestamp();
        bool cacheHit = _cache.TryGet(prefixed, out float[] queryVector);
        if (!cacheHit)
        {
            queryVector = await _embedder.EmbedAsync(prefixed, _options.MaxLength, cancellationToken);
            _cache.Set(prefixed, queryVector);
        }

        double embedMs = Stopwatch.GetElapsedTime(tEmb).TotalMilliseconds;

        string? cat = string.IsNullOrWhiteSpace(request.Category) ? null : request.Category.Trim();
        string? prod = string.IsNullOrWhiteSpace(request.Product) ? null : request.Product.Trim();
        string? ver = string.IsNullOrWhiteSpace(request.Version) ? null : request.Version.Trim();
        int fetchLimit = request.DedupPerSection ? System.Math.Min(150, topK * 4) : topK;
        int poolSize = System.Math.Max(60, fetchLimit * 2);

        (IReadOnlyList<SearchHitDto> rawHits, double searchMs) = await _repository.SearchHybridRrfAsync(
            _options.TenantId,
            queryVector,
            expanded,
            cat,
            prod,
            ver,
            fetchLimit,
            poolSize,
            efSearch,
            cancellationToken);

        IReadOnlyList<SearchHitDto> finalHits = request.DedupPerSection
            ? DeduplicatePerSection(rawHits, topK)
            : rawHits;

        string summary = BuildGroundedSummary(trimmed, finalHits, request.WithDiagnostics);

        return new SearchResponse(
            Query: trimmed,
            ExpandedQuery: expanded,
            Backend: "PostgreSQL 18 + pgvector halfvec(512) Hybrid RRF",
            EngineName: HttpEmbeddingClient.EngineName,
            ModelId: _options.ModelId,
            Dimension: _options.Dimension,
            EmbedMilliseconds: System.Math.Round(embedMs, 3),
            SearchMilliseconds: System.Math.Round(searchMs, 3),
            CacheHit: cacheHit,
            TotalMatches: finalHits.Count,
            Results: finalHits,
            GroundedSummary: summary);
    }

    public Task<SectionLookupResult?> LookupSectionAsync(
        string documentId,
        string sectionTitle,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionTitle);
        return _repository.LookupSectionAsync(_options.TenantId, documentId.Trim(), sectionTitle.Trim(), cancellationToken);
    }

    public Task<IReadOnlyList<DocumentSummary>> ListDocumentsAsync(
        string? category = null,
        string? product = null,
        string? version = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        int capped = System.Math.Clamp(limit, 1, 500);
        return _repository.ListDocumentsAsync(
            _options.TenantId,
            string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
            string.IsNullOrWhiteSpace(product) ? null : product.Trim(),
            string.IsNullOrWhiteSpace(version) ? null : version.Trim(),
            capped,
            cancellationToken);
    }

    public Task<IReadOnlyList<CategoryCount>> ListCategoriesAsync(CancellationToken cancellationToken = default)
    {
        return _repository.ListCategoriesAsync(_options.TenantId, cancellationToken);
    }

    public Task<DocumentSummary?> GetDocumentAsync(string documentId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        return _repository.GetDocumentAsync(_options.TenantId, documentId.Trim(), cancellationToken);
    }

    public Task<KbArticleResult?> GetKbArticleAsync(int kbNumber, CancellationToken cancellationToken = default)
    {
        return _repository.GetKbArticleAsync(_options.TenantId, kbNumber, cancellationToken);
    }

    public async Task<CorpusStatusSnapshot> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            (int docs, int chunks, string cMerkle, string vMerkle) = await _repository.GetCountsAndMerkleAsync(
                _options.TenantId,
                cancellationToken);

            return new CorpusStatusSnapshot(
                Healthy: chunks > 0,
                Reason: chunks > 0 ? null : "Corpus contains zero chunks.",
                ServerName: ServerIdentity.Name,
                ServerVersion: ServerIdentity.Version,
                Runtime: RuntimeInformation.FrameworkDescription,
                Architecture: RuntimeInformation.ProcessArchitecture.ToString(),
                SimdBackend: SimdVectorMath.ActiveSimdBackend,
                ActiveSearchBackend: "PostgreSQL 18 + pgvector halfvec(512) Hybrid RRF",
                EmbeddingEngine: HttpEmbeddingClient.EngineName,
                ModelId: _options.ModelId,
                Dimension: _options.Dimension,
                DocumentCount: docs,
                ChunkCount: chunks,
                ChunkMerkleRootSha256: cMerkle,
                VectorMerkleRootSha256: vMerkle,
                CacheHits: _cache.Hits,
                CacheMisses: _cache.Misses,
                CacheEntries: _cache.Count,
                StartedAtUtc: _startedAtUtc,
                Protocols: SupportedProtocols);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new CorpusStatusSnapshot(
                Healthy: false,
                Reason: ex.Message,
                ServerName: ServerIdentity.Name,
                ServerVersion: ServerIdentity.Version,
                Runtime: RuntimeInformation.FrameworkDescription,
                Architecture: RuntimeInformation.ProcessArchitecture.ToString(),
                SimdBackend: SimdVectorMath.ActiveSimdBackend,
                ActiveSearchBackend: "PostgreSQL 18 + pgvector halfvec(512) Hybrid RRF",
                EmbeddingEngine: HttpEmbeddingClient.EngineName,
                ModelId: _options.ModelId,
                Dimension: _options.Dimension,
                DocumentCount: 0,
                ChunkCount: 0,
                ChunkMerkleRootSha256: string.Empty,
                VectorMerkleRootSha256: string.Empty,
                CacheHits: _cache.Hits,
                CacheMisses: _cache.Misses,
                CacheEntries: _cache.Count,
                StartedAtUtc: _startedAtUtc,
                Protocols: SupportedProtocols);
        }
    }

    public ValueTask DisposeAsync()
    {
        _embedder.Dispose();
        return _repository.DisposeAsync();
    }

    private static List<SearchHitDto> DeduplicatePerSection(IReadOnlyList<SearchHitDto> hits, int topK)
    {
        List<SearchHitDto> result = new(System.Math.Min(topK, hits.Count));
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < hits.Count && result.Count < topK; i++)
        {
            SearchHitDto h = hits[i];
            string key = string.Concat(h.DocumentId, "\u001f", h.SectionTitle);
            if (seen.Add(key))
            {
                result.Add(h with { Rank = result.Count + 1 });
            }
        }

        return result;
    }

    private static string BuildGroundedSummary(string query, IReadOnlyList<SearchHitDto> hits, bool includeDiagnostics)
    {
        if (hits.Count == 0)
        {
            return $"No grounded Nutanix documentation passages found for query: \"{query}\".";
        }

        StringBuilder sb = new(1024);
        sb.AppendLine(CultureInfo.InvariantCulture, $"Grounded Nutanix documentation evidence for: \"{query}\"");
        sb.AppendLine();

        for (int i = 0; i < hits.Count; i++)
        {
            SearchHitDto hit = hits[i];
            string excerpt = hit.Content.Length > 360
                ? string.Concat(hit.Content.AsSpan(0, 360), "...")
                : hit.Content;
            excerpt = excerpt.Replace('\n', ' ').Replace('\r', ' ');

            if (includeDiagnostics)
            {
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"[{hit.Rank}] {hit.Citation} [dense={hit.DenseScore:F4}, lex={hit.LexicalScore:F2}, rrf={hit.FusedScore:F4}]");
            }
            else
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"[{hit.Rank}] {hit.Citation}");
            }

            sb.AppendLine(CultureInfo.InvariantCulture, $"    {excerpt}");
        }

        return sb.ToString();
    }
}
