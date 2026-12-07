using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using NutanixMcp.Core.Models;
using NutanixMcp.Server.Services;

namespace NutanixMcp.Server.Mcp;

[McpServerToolType]
public sealed class NutanixMcpTools
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly IRagKnowledgeService _service;

    public NutanixMcpTools(IRagKnowledgeService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
    }

    [McpServerTool(Name = "search_docs", Title = "Search Nutanix Documentation", ReadOnly = true, Idempotent = true)]
    [Description("Hybrid semantic (Arctic-Embed-L-v2.0 512d MRL) + bilingual FTS RRF search across Nutanix documentation and KB articles. Supports EN and RU queries with automatic acronym expansion.")]
    public async Task<string> SearchDocsAsync(
        [Description("Natural-language query, e.g. 'AHV virtual switch VLAN configuration' or Russian query.")] string query,
        [Description("Max results (1-50, default 10).")] int topK = 10,
        [Description("Optional category filter (e.g. 'ahv', 'aos', 'kb', 'files', 'ndb', 'flow', 'prism-central', 'lcm').")] string? category = null,
        [Description("Optional product filter.")] string? product = null,
        [Description("Optional version filter (e.g. '10.0', '7.5').")] string? version = null,
        [Description("Include per-stage diagnostics (dense/lexical/RRF scores and timings).")] bool withDiagnostics = false,
        [Description("Deduplicate results per document + section.")] bool dedupPerSection = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new McpProtocolException("Parameter 'query' must not be empty.", McpErrorCode.InvalidParams);
        }

        if (query.Trim().Length > RagKnowledgeService.MaxQueryLength)
        {
            throw new McpProtocolException(
                string.Create(CultureInfo.InvariantCulture, $"Query exceeds {RagKnowledgeService.MaxQueryLength} characters."),
                McpErrorCode.InvalidParams);
        }

        SearchResponse response = await _service.SearchAsync(
            new SearchRequest(query, topK, category, product, version, dedupPerSection, withDiagnostics),
            cancellationToken);

        return JsonSerializer.Serialize(response, JsonOptions);
    }

    [McpServerTool(Name = "lookup_section", Title = "Lookup Document Section", ReadOnly = true, Idempotent = true)]
    [Description("Return the full concatenated text of a named section within a Nutanix document in chunk order.")]
    public async Task<string> LookupSectionAsync(
        [Description("Exact document_id from search_docs or list_documents.")] string documentId,
        [Description("Exact section_title from search_docs.")] string sectionTitle,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(documentId) || string.IsNullOrWhiteSpace(sectionTitle))
        {
            throw new McpProtocolException("Parameters 'documentId' and 'sectionTitle' are required.", McpErrorCode.InvalidParams);
        }

        SectionLookupResult? section = await _service.LookupSectionAsync(documentId, sectionTitle, cancellationToken);
        if (section is null)
        {
            throw new McpProtocolException($"Section '{sectionTitle}' in document '{documentId}' was not found.", McpErrorCode.InvalidParams);
        }

        return JsonSerializer.Serialize(section, JsonOptions);
    }

    [McpServerTool(Name = "list_documents", Title = "List Nutanix Documents", ReadOnly = true, Idempotent = true)]
    [Description("List Nutanix documents in the corpus, optionally filtered by category, product, or version.")]
    public async Task<string> ListDocumentsAsync(
        [Description("Optional category filter.")] string? category = null,
        [Description("Optional product filter.")] string? product = null,
        [Description("Optional version filter.")] string? version = null,
        [Description("Maximum rows returned (1-500, default 100).")] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DocumentSummary> docs = await _service.ListDocumentsAsync(category, product, version, limit, cancellationToken);
        return JsonSerializer.Serialize(new { count = docs.Count, documents = docs }, JsonOptions);
    }

    [McpServerTool(Name = "list_categories", Title = "List Nutanix Categories", ReadOnly = true, Idempotent = true)]
    [Description("List all Nutanix document categories with document and chunk counts.")]
    public async Task<string> ListCategoriesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<CategoryCount> cats = await _service.ListCategoriesAsync(cancellationToken);
        return JsonSerializer.Serialize(new { count = cats.Count, categories = cats }, JsonOptions);
    }

    [McpServerTool(Name = "get_document", Title = "Get Nutanix Document Metadata", ReadOnly = true, Idempotent = true)]
    [Description("Fetch full metadata and chunk count for a single Nutanix document.")]
    public async Task<string> GetDocumentAsync(
        [Description("Exact document_id from search_docs or list_documents.")] string documentId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(documentId))
        {
            throw new McpProtocolException("Parameter 'documentId' is required.", McpErrorCode.InvalidParams);
        }

        DocumentSummary? doc = await _service.GetDocumentAsync(documentId, cancellationToken);
        if (doc is null)
        {
            throw new McpProtocolException($"Document '{documentId}' was not found.", McpErrorCode.InvalidParams);
        }

        return JsonSerializer.Serialize(doc, JsonOptions);
    }

    [McpServerTool(Name = "get_kb_article", Title = "Get Nutanix KB Article", ReadOnly = true, Idempotent = true)]
    [Description("Direct O(1) lookup of a Nutanix KB article by its KB-NNNNN identifier. Returns metadata and full article body.")]
    public async Task<string> GetKbArticleAsync(
        [Description("KB number (e.g. 'KB-12345' or '12345').")] string kbNumber,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseKbNumber(kbNumber, out int kb))
        {
            throw new McpProtocolException($"Could not parse KB number from '{kbNumber}'.", McpErrorCode.InvalidParams);
        }

        KbArticleResult? article = await _service.GetKbArticleAsync(kb, cancellationToken);
        if (article is null)
        {
            throw new McpProtocolException(
                string.Create(CultureInfo.InvariantCulture, $"KB-{kb} was not found."),
                McpErrorCode.InvalidParams);
        }

        return JsonSerializer.Serialize(article, JsonOptions);
    }

    [McpServerTool(Name = "get_status", Title = "Get Nutanix MCP Server Status", ReadOnly = true, Idempotent = true)]
    [Description("Return health, document/chunk counts, active PG18 + shared OpenVINO embedder backend, Merkle roots, and cache stats.")]
    public async Task<string> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        CorpusStatusSnapshot status = await _service.GetStatusAsync(cancellationToken);
        return JsonSerializer.Serialize(status, JsonOptions);
    }

    internal static bool TryParseKbNumber(string? raw, out int kbNumber)
    {
        kbNumber = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        if (trimmed.StartsWith("KB-", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[3..];
        }
        else if (trimmed.StartsWith("KB", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[2..];
        }

        return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out kbNumber) && kbNumber > 0;
    }
}
