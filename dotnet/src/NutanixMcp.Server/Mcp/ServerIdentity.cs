using ModelContextProtocol.Protocol;

namespace NutanixMcp.Server.Mcp;

public static class ServerIdentity
{
    public const string Name = "nutanix-mcp";
    public const string Title = "Nutanix Documentation Multi-Protocol RAG Server";
    public const string Version = "1.0.0";

    public const string Instructions =
        "Use search_docs for hybrid semantic + lexical retrieval across Nutanix documentation and KB articles (AHV, AOS, Prism Central, Flow, NDB, Files, LCM, DR). " +
        "Use get_kb_article for direct O(1) lookup by KB-NNNNN number, lookup_section to hydrate complete sections, list_categories/list_documents to discover filters, and always cite Document Title, KB number, section, and chunk_id.";

    public static Implementation CreateImplementation()
    {
        return new Implementation
        {
            Name = Name,
            Title = Title,
            Version = Version,
        };
    }
}
