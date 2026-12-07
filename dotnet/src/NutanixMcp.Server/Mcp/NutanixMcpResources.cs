using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NutanixMcp.Core.Models;
using NutanixMcp.Server.Services;

namespace NutanixMcp.Server.Mcp;

[McpServerResourceType]
public sealed class NutanixMcpResources
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly IRagKnowledgeService _service;

    public NutanixMcpResources(IRagKnowledgeService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
    }

    [McpServerResource(UriTemplate = "nutanix://catalog", Name = "Nutanix Document Catalog", MimeType = "application/json")]
    [Description("JSON catalog of top indexed Nutanix documents.")]
    public async Task<ResourceContents> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DocumentSummary> docs = await _service.ListDocumentsAsync(limit: 200, cancellationToken: cancellationToken);
        return new TextResourceContents
        {
            Uri = "nutanix://catalog",
            MimeType = "application/json",
            Text = JsonSerializer.Serialize(docs, JsonOptions),
        };
    }

    [McpServerResource(UriTemplate = "nutanix://categories", Name = "Nutanix Categories", MimeType = "application/json")]
    [Description("JSON summary of all Nutanix documentation categories and chunk counts.")]
    public async Task<ResourceContents> GetCategoriesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<CategoryCount> cats = await _service.ListCategoriesAsync(cancellationToken);
        return new TextResourceContents
        {
            Uri = "nutanix://categories",
            MimeType = "application/json",
            Text = JsonSerializer.Serialize(cats, JsonOptions),
        };
    }

    [McpServerResource(UriTemplate = "nutanix://status", Name = "Nutanix Server Status", MimeType = "application/json")]
    [Description("Live PostgreSQL 18 + shared OpenVINO embedder runtime status and Merkle roots.")]
    public async Task<ResourceContents> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        CorpusStatusSnapshot status = await _service.GetStatusAsync(cancellationToken);
        return new TextResourceContents
        {
            Uri = "nutanix://status",
            MimeType = "application/json",
            Text = JsonSerializer.Serialize(status, JsonOptions),
        };
    }

    [McpServerResource(UriTemplate = "nutanix://document/{documentId}", Name = "Nutanix Document", MimeType = "application/json")]
    [Description("Full metadata for a single Nutanix document by documentId.")]
    public async Task<ResourceContents> GetDocumentResourceAsync(string documentId, CancellationToken cancellationToken = default)
    {
        DocumentSummary? doc = await _service.GetDocumentAsync(documentId, cancellationToken);
        if (doc is null)
        {
            throw new McpProtocolException($"Resource nutanix://document/{documentId} not found.", McpErrorCode.InvalidParams);
        }

        return new TextResourceContents
        {
            Uri = $"nutanix://document/{doc.DocumentId}",
            MimeType = "application/json",
            Text = JsonSerializer.Serialize(doc, JsonOptions),
        };
    }

    [McpServerResource(UriTemplate = "nutanix://kb/{kbNumber}", Name = "Nutanix KB Article", MimeType = "text/markdown")]
    [Description("Full Markdown body of a Nutanix KB article by numeric KB-NNNNN identifier.")]
    public async Task<ResourceContents> GetKbResourceAsync(string kbNumber, CancellationToken cancellationToken = default)
    {
        if (!NutanixMcpTools.TryParseKbNumber(kbNumber, out int kb))
        {
            throw new McpProtocolException($"Invalid KB identifier '{kbNumber}'.", McpErrorCode.InvalidParams);
        }

        KbArticleResult? article = await _service.GetKbArticleAsync(kb, cancellationToken);
        if (article is null)
        {
            throw new McpProtocolException(
                string.Create(CultureInfo.InvariantCulture, $"Resource nutanix://kb/{kb} not found."),
                McpErrorCode.InvalidParams);
        }

        StringBuilder sb = new(2048);
        sb.AppendLine(CultureInfo.InvariantCulture, $"# KB-{article.KbNumber}: {article.Title}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Document ID**: `{article.DocumentId}`");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Category**: `{article.Category}` | **Version**: `{article.Version}`");
        if (!string.IsNullOrWhiteSpace(article.Url))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- **URL**: {article.Url}");
        }

        sb.AppendLine();
        sb.AppendLine(article.Body);

        return new TextResourceContents
        {
            Uri = string.Create(CultureInfo.InvariantCulture, $"nutanix://kb/{article.KbNumber}"),
            MimeType = "text/markdown",
            Text = sb.ToString(),
        };
    }
}
