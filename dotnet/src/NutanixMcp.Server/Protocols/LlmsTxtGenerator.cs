using System.Globalization;
using System.Text;
using NutanixMcp.Core.Models;
using NutanixMcp.Server.Mcp;
using NutanixMcp.Server.Services;

namespace NutanixMcp.Server.Protocols;

public static class LlmsTxtGenerator
{
    public static async Task<string> GenerateAsync(
        Uri baseUri,
        IRagKnowledgeService service,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentNullException.ThrowIfNull(service);

        string root = baseUri.AbsoluteUri.TrimEnd('/');
        CorpusStatusSnapshot status = await service.GetStatusAsync(cancellationToken);
        IReadOnlyList<CategoryCount> categories = await service.ListCategoriesAsync(cancellationToken);

        StringBuilder sb = new(2048);
        sb.AppendLine(CultureInfo.InvariantCulture, $"# {ServerIdentity.Name}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"> Grounded Nutanix documentation & KB RAG server ({status.DocumentCount} documents, {status.ChunkCount} chunks) powered by {status.ModelId} ({status.Dimension}d MRL) and {status.ActiveSearchBackend}.");
        sb.AppendLine();
        sb.AppendLine("## Agent Protocol Endpoints");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- [MCP Streamable HTTP]({root}/mcp): 7 read-only/idempotent tools, 5 resource templates, 3 prompts");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- [A2A v1.0 Agent Card]({root}/.well-known/agent-card.json): Agent2Agent discovery manifest");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- [A2A v1.0 JSON-RPC]({root}/a2a/v1): `message/send`, `tasks/get`, `tasks/cancel`");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- [OpenAPI 3.2 Schema]({root}/openapi/v1.json): Machine-readable REST schema");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- [REST Search API]({root}/api/v1/search): `POST` hybrid semantic + bilingual FTS RRF search");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- [Health & Readiness]({root}/readyz): Live PostgreSQL 18 corpus readiness probe");
        sb.AppendLine();
        sb.AppendLine("## Categories");
        sb.AppendLine();
        for (int i = 0; i < categories.Count; i++)
        {
            CategoryCount c = categories[i];
            sb.AppendLine(CultureInfo.InvariantCulture, $"- `{c.Category}`: {c.Documents} documents, {c.Chunks} chunks");
        }

        return sb.ToString();
    }
}
