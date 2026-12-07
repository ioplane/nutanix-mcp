using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using NutanixMcp.Core.Models;
using NutanixMcp.Core.Retrieval;
using Pgvector;

namespace NutanixMcp.Server.Services;

/// <summary>
/// Direct PostgreSQL 18.7 + pgvector 0.8.7 repository using <see cref="NpgsqlDataSource"/>,
/// parameterized SQL only, transaction-scoped <c>SET LOCAL hnsw.iterative_scan = strict_order</c>,
/// and defence-in-depth Row-Level Security (<c>app.tenant_id</c>).
/// </summary>
public sealed class PostgresRagRepository : IAsyncDisposable
{
    private const string HybridRrfSql = """
        WITH dense_top AS (
            SELECT
                c.chunk_id,
                c.document_id,
                d.title,
                d.slug,
                d.url,
                d.category,
                d.product,
                d.version,
                d.kb_number,
                c.section_title,
                c.page_start,
                c.page_end,
                c.text_sha256,
                c.content,
                (1.0 - (c.embedding_fp16 <=> $2))::real AS dense_score,
                ROW_NUMBER() OVER (ORDER BY c.embedding_fp16 <=> $2) AS dense_rank
            FROM rag_chunks c
            INNER JOIN rag_documents d
                ON d.tenant_id = c.tenant_id AND d.document_id = c.document_id
            WHERE c.tenant_id = $1
              AND ($6::text IS NULL OR lower(d.category) = lower($6))
              AND ($7::text IS NULL OR lower(d.product) = lower($7))
              AND ($8::text IS NULL OR lower(d.version) = lower($8))
            ORDER BY c.embedding_fp16 <=> $2
            LIMIT $4
        ),
        fts_top AS (
            SELECT
                c.chunk_id,
                c.document_id,
                d.title,
                d.slug,
                d.url,
                d.category,
                d.product,
                d.version,
                d.kb_number,
                c.section_title,
                c.page_start,
                c.page_end,
                c.text_sha256,
                c.content,
                (
                    ts_rank_cd(c.fts_tsv, websearch_to_tsquery('english', $3)) +
                    ts_rank_cd(c.fts_tsv, websearch_to_tsquery('russian', $3))
                )::real AS fts_score,
                ROW_NUMBER() OVER (
                    ORDER BY (
                        ts_rank_cd(c.fts_tsv, websearch_to_tsquery('english', $3)) +
                        ts_rank_cd(c.fts_tsv, websearch_to_tsquery('russian', $3))
                    ) DESC
                ) AS fts_rank
            FROM rag_chunks c
            INNER JOIN rag_documents d
                ON d.tenant_id = c.tenant_id AND d.document_id = c.document_id
            WHERE c.tenant_id = $1
              AND ($6::text IS NULL OR lower(d.category) = lower($6))
              AND ($7::text IS NULL OR lower(d.product) = lower($7))
              AND ($8::text IS NULL OR lower(d.version) = lower($8))
              AND (
                  c.fts_tsv @@ websearch_to_tsquery('english', $3)
                  OR c.fts_tsv @@ websearch_to_tsquery('russian', $3)
              )
            ORDER BY fts_score DESC
            LIMIT $4
        )
        SELECT
            COALESCE(d.chunk_id, f.chunk_id) AS chunk_id,
            COALESCE(d.document_id, f.document_id) AS document_id,
            COALESCE(d.title, f.title) AS title,
            COALESCE(d.slug, f.slug) AS slug,
            COALESCE(d.url, f.url) AS url,
            COALESCE(d.category, f.category) AS category,
            COALESCE(d.product, f.product) AS product,
            COALESCE(d.version, f.version) AS version,
            COALESCE(d.kb_number, f.kb_number) AS kb_number,
            COALESCE(d.section_title, f.section_title) AS section_title,
            COALESCE(d.page_start, f.page_start) AS page_start,
            COALESCE(d.page_end, f.page_end) AS page_end,
            COALESCE(d.text_sha256, f.text_sha256) AS text_sha256,
            COALESCE(d.content, f.content) AS content,
            COALESCE(d.dense_score, 0.0::real) AS dense_score,
            COALESCE(f.fts_score, 0.0::real) AS fts_score,
            (
                COALESCE(1.0 / (60.0 + d.dense_rank), 0.0) +
                COALESCE(1.0 / (60.0 + f.fts_rank), 0.0)
            )::real AS rrf_score
        FROM dense_top d
        FULL OUTER JOIN fts_top f ON d.chunk_id = f.chunk_id
        ORDER BY rrf_score DESC
        LIMIT $5
        """;

    private readonly NpgsqlDataSource _dataSource;

    public PostgresRagRepository(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        NpgsqlDataSourceBuilder builder = new(connectionString);
        builder.UseVector();
        _dataSource = builder.Build();
    }

    public async Task<(IReadOnlyList<SearchHitDto> Hits, double ElapsedMs)> SearchHybridRrfAsync(
        string tenantId,
        ReadOnlyMemory<float> unitQueryEmbedding,
        string queryText,
        string? category,
        string? product,
        string? version,
        int fetchLimit,
        int candidatePool,
        int efSearch,
        CancellationToken cancellationToken = default)
    {
        HalfVector queryHalfVec = new(ToHalfArray(unitQueryEmbedding.Span));

        long t0 = Stopwatch.GetTimestamp();
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);

        await SetTenantAndHnswAsync(conn, tx, tenantId, efSearch, cancellationToken);

        List<SearchHitDto> hits = new(fetchLimit);
        await using (NpgsqlCommand cmd = new(HybridRrfSql, conn, tx))
        {
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(queryHalfVec);
            cmd.Parameters.AddWithValue(queryText);
            cmd.Parameters.AddWithValue(candidatePool);
            cmd.Parameters.AddWithValue(fetchLimit);
            cmd.Parameters.AddWithValue((object?)category ?? DBNull.Value);
            cmd.Parameters.AddWithValue((object?)product ?? DBNull.Value);
            cmd.Parameters.AddWithValue((object?)version ?? DBNull.Value);

            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
            int rank = 1;
            while (await reader.ReadAsync(cancellationToken))
            {
                string chunkId = reader.GetString(0);
                string docId = reader.GetString(1);
                string title = reader.GetString(2);
                string slug = reader.GetString(3);
                string url = reader.GetString(4);
                string cat = reader.GetString(5);
                string prod = reader.GetString(6);
                string ver = reader.GetString(7);
                int? rawKbNum = await reader.IsDBNullAsync(8, cancellationToken) ? null : reader.GetInt32(8);
                int? kbNum = KbIdentifierParser.Resolve(rawKbNum, docId);
                string sec = reader.GetString(9);
                int pageStart = reader.GetInt32(10);
                int pageEnd = reader.GetInt32(11);
                string sha = reader.GetString(12);
                string content = reader.GetString(13);
                float dense = reader.GetFloat(14);
                float lex = reader.GetFloat(15);
                float rrf = reader.GetFloat(16);

                string citation = BuildCitation(title, kbNum, sec, pageStart, pageEnd, chunkId);
                hits.Add(new SearchHitDto(
                    Rank: rank++,
                    ChunkId: chunkId,
                    DocumentId: docId,
                    DocumentTitle: title,
                    DocumentSlug: slug,
                    DocumentUrl: url,
                    Category: cat,
                    Product: prod,
                    Version: ver,
                    KbNumber: kbNum,
                    SectionTitle: sec,
                    PageStart: pageStart,
                    PageEnd: pageEnd,
                    TextSha256: sha,
                    DenseScore: dense,
                    LexicalScore: lex,
                    FusedScore: rrf,
                    Content: content,
                    Citation: citation));
            }
        }

        await tx.CommitAsync(cancellationToken);
        return (hits, Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
    }

    public async Task<SectionLookupResult?> LookupSectionAsync(
        string tenantId,
        string documentId,
        string sectionTitle,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);
        await SetTenantAsync(conn, tx, tenantId, cancellationToken);

        const string sql = """
            SELECT content, page_start, page_end
            FROM rag_chunks
            WHERE tenant_id = $1 AND document_id = $2 AND section_title = $3
            ORDER BY chunk_index
            """;

        List<string> texts = [];
        int minPage = int.MaxValue;
        int maxPage = 0;

        await using (NpgsqlCommand cmd = new(sql, conn, tx))
        {
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(documentId);
            cmd.Parameters.AddWithValue(sectionTitle);

            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                texts.Add(reader.GetString(0));
                int ps = reader.GetInt32(1);
                int pe = reader.GetInt32(2);
                if (ps < minPage)
                {
                    minPage = ps;
                }

                if (pe > maxPage)
                {
                    maxPage = pe;
                }
            }
        }

        await tx.CommitAsync(cancellationToken);
        if (texts.Count == 0)
        {
            return null;
        }

        return new SectionLookupResult(
            DocumentId: documentId,
            SectionTitle: sectionTitle,
            ChunkCount: texts.Count,
            PageStart: minPage == int.MaxValue ? 1 : minPage,
            PageEnd: System.Math.Max(1, maxPage),
            Body: string.Join("\n\n", texts));
    }

    public async Task<IReadOnlyList<DocumentSummary>> ListDocumentsAsync(
        string tenantId,
        string? category,
        string? product,
        string? version,
        int limit,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);
        await SetTenantAsync(conn, tx, tenantId, cancellationToken);

        const string sql = """
            SELECT document_id, slug, title, url, category, product, version, doc_type,
                   kb_number, tags_json::text, pages, section_count, chunk_count, content_sha256, ingested_at
            FROM rag_documents
            WHERE tenant_id = $1
              AND ($2::text IS NULL OR lower(category) = lower($2))
              AND ($3::text IS NULL OR lower(product) = lower($3))
              AND ($4::text IS NULL OR lower(version) = lower($4))
            ORDER BY category, title
            LIMIT $5
            """;

        List<DocumentSummary> rows = new(System.Math.Min(limit, 500));
        await using (NpgsqlCommand cmd = new(sql, conn, tx))
        {
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue((object?)category ?? DBNull.Value);
            cmd.Parameters.AddWithValue((object?)product ?? DBNull.Value);
            cmd.Parameters.AddWithValue((object?)version ?? DBNull.Value);
            cmd.Parameters.AddWithValue(limit);

            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(await ReadDocumentAsync(reader, cancellationToken));
            }
        }

        await tx.CommitAsync(cancellationToken);
        return rows;
    }

    public async Task<IReadOnlyList<CategoryCount>> ListCategoriesAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);
        await SetTenantAsync(conn, tx, tenantId, cancellationToken);

        const string sql = """
            SELECT category, COUNT(*)::int AS docs, COALESCE(SUM(chunk_count), 0)::int AS chunks
            FROM rag_documents
            WHERE tenant_id = $1
            GROUP BY category
            ORDER BY category
            """;

        List<CategoryCount> rows = [];
        await using (NpgsqlCommand cmd = new(sql, conn, tx))
        {
            cmd.Parameters.AddWithValue(tenantId);
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new CategoryCount(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2)));
            }
        }

        await tx.CommitAsync(cancellationToken);
        return rows;
    }

    public async Task<DocumentSummary?> GetDocumentAsync(
        string tenantId,
        string documentId,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);
        await SetTenantAsync(conn, tx, tenantId, cancellationToken);

        const string sql = """
            SELECT document_id, slug, title, url, category, product, version, doc_type,
                   kb_number, tags_json::text, pages, section_count, chunk_count, content_sha256, ingested_at
            FROM rag_documents
            WHERE tenant_id = $1 AND document_id = $2
            LIMIT 1
            """;

        DocumentSummary? doc = null;
        await using (NpgsqlCommand cmd = new(sql, conn, tx))
        {
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(documentId);
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                doc = await ReadDocumentAsync(reader, cancellationToken);
            }
        }

        await tx.CommitAsync(cancellationToken);
        return doc;
    }

    public async Task<KbArticleResult?> GetKbArticleAsync(
        string tenantId,
        int kbNumber,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);
        await SetTenantAsync(conn, tx, tenantId, cancellationToken);

        const string docSql = """
            SELECT document_id, slug, title, url, category, product, version, doc_type,
                   kb_number, tags_json::text, pages, section_count, chunk_count, content_sha256, ingested_at
            FROM rag_documents
            WHERE tenant_id = $1
              AND (kb_number = $2 OR upper(document_id) = $3)
            LIMIT 1
            """;

        string canonicalDocId = string.Create(CultureInfo.InvariantCulture, $"KB-{kbNumber}");
        DocumentSummary? doc = null;
        await using (NpgsqlCommand cmd = new(docSql, conn, tx))
        {
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(kbNumber);
            cmd.Parameters.AddWithValue(canonicalDocId);
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                doc = await ReadDocumentAsync(reader, cancellationToken);
            }
        }

        if (doc is null)
        {
            await tx.CommitAsync(cancellationToken);
            return null;
        }

        const string chunkSql = """
            SELECT content
            FROM rag_chunks
            WHERE tenant_id = $1 AND document_id = $2
            ORDER BY chunk_index
            """;

        List<string> chunks = [];
        await using (NpgsqlCommand cCmd = new(chunkSql, conn, tx))
        {
            cCmd.Parameters.AddWithValue(tenantId);
            cCmd.Parameters.AddWithValue(doc.DocumentId);
            await using NpgsqlDataReader reader = await cCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                chunks.Add(reader.GetString(0));
            }
        }

        await tx.CommitAsync(cancellationToken);
        return new KbArticleResult(
            KbNumber: kbNumber,
            DocumentId: doc.DocumentId,
            Title: doc.Title,
            Url: doc.Url,
            Category: doc.Category,
            Product: doc.Product,
            Version: doc.Version,
            Tags: doc.Tags,
            ChunkCount: chunks.Count,
            Body: string.Join("\n\n", chunks));
    }

    public async Task<(int DocCount, int ChunkCount, string ChunkMerkle, string VecMerkle)> GetCountsAndMerkleAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);
        await SetTenantAsync(conn, tx, tenantId, cancellationToken);

        const string sql = """
            SELECT
                (SELECT COUNT(*)::int FROM rag_documents WHERE tenant_id = $1),
                (SELECT COUNT(*)::int FROM rag_chunks WHERE tenant_id = $1),
                COALESCE((SELECT chunk_merkle_root_sha256 FROM rag_corpus_snapshots WHERE tenant_id = $1 ORDER BY created_at DESC LIMIT 1), ''),
                COALESCE((SELECT vector_merkle_root_sha256 FROM rag_corpus_snapshots WHERE tenant_id = $1 ORDER BY created_at DESC LIMIT 1), '')
            """;

        int docs = 0;
        int chunks = 0;
        string cMerkle = string.Empty;
        string vMerkle = string.Empty;

        await using (NpgsqlCommand cmd = new(sql, conn, tx))
        {
            cmd.Parameters.AddWithValue(tenantId);
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                docs = reader.GetInt32(0);
                chunks = reader.GetInt32(1);
                cMerkle = reader.GetString(2);
                vMerkle = reader.GetString(3);
            }
        }

        await tx.CommitAsync(cancellationToken);
        return (docs, chunks, cMerkle, vMerkle);
    }

    public ValueTask DisposeAsync()
    {
        return _dataSource.DisposeAsync();
    }

    private static async Task SetTenantAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string tenantId,
        CancellationToken ct)
    {
        await using NpgsqlCommand cmd = new("SELECT set_config('app.tenant_id', $1, true)", conn, tx);
        cmd.Parameters.AddWithValue(tenantId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task SetTenantAndHnswAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string tenantId,
        int efSearch,
        CancellationToken ct)
    {
        await using NpgsqlCommand cmd = new(
            "SELECT set_config('hnsw.ef_search', $1, true), set_config('hnsw.iterative_scan', 'strict_order', true), set_config('app.tenant_id', $2, true)",
            conn,
            tx);
        cmd.Parameters.AddWithValue(efSearch.ToString(CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue(tenantId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<DocumentSummary> ReadDocumentAsync(NpgsqlDataReader reader, CancellationToken ct)
    {
        string docId = reader.GetString(0);
        int? rawKbNum = await reader.IsDBNullAsync(8, ct) ? null : reader.GetInt32(8);
        int? kbNum = KbIdentifierParser.Resolve(rawKbNum, docId);
        string tagsRaw = reader.GetString(9);
        string[] tags = ParseTags(tagsRaw);
        return new DocumentSummary(
            DocumentId: docId,
            Slug: reader.GetString(1),
            Title: reader.GetString(2),
            Url: reader.GetString(3),
            Category: reader.GetString(4),
            Product: reader.GetString(5),
            Version: reader.GetString(6),
            DocType: reader.GetString(7),
            KbNumber: kbNum,
            Tags: tags,
            Pages: reader.GetInt32(10),
            SectionCount: reader.GetInt32(11),
            ChunkCount: reader.GetInt32(12),
            ContentSha256: reader.GetString(13),
            IngestedAt: await reader.GetFieldValueAsync<DateTimeOffset>(14, ct));
    }

    private static string[] ParseTags(string tagsRaw)
    {
        if (string.IsNullOrWhiteSpace(tagsRaw))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(tagsRaw) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static Half[] ToHalfArray(ReadOnlySpan<float> source)
    {
        Half[] dest = new Half[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            dest[i] = (Half)source[i];
        }

        return dest;
    }

    private static string BuildCitation(string title, int? kbNumber, string section, int pageStart, int pageEnd, string chunkId)
    {
        string kbPart = kbNumber.HasValue ? string.Create(CultureInfo.InvariantCulture, $"KB-{kbNumber.Value}, ") : string.Empty;
        string secPart = string.IsNullOrWhiteSpace(section) ? string.Empty : $"{section}, ";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{title} ({kbPart}{secPart}p.{pageStart}-{pageEnd}, chunk={chunkId})");
    }
}
