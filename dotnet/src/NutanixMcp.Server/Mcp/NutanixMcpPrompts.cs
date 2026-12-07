using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Server;

namespace NutanixMcp.Server.Mcp;

[McpServerPromptType]
public static class NutanixMcpPrompts
{
    [McpServerPrompt(Name = "nutanix_troubleshoot")]
    [Description("Investigate a Nutanix AHV/AOS/Prism/Files/NDB issue using grounded docs and KB articles.")]
    public static ChatMessage Troubleshoot(
        [Description("Symptom, error message, or NCC check name.")] string symptom,
        [Description("Optional AOS/AHV/Prism Central version.")] string version = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symptom);
        string text = string.Create(
            CultureInfo.InvariantCulture,
            $"""
            Troubleshoot the following Nutanix issue using nutanix-mcp tools:
            Symptom: {symptom}
            Version filter: {(string.IsNullOrWhiteSpace(version) ? "all versions" : version)}

            Required steps:
            1. Call search_docs(query="{symptom}", category="kb", topK=6, dedupPerSection=true) for matching KB articles.
            2. Call search_docs(query="{symptom}", topK=6, dedupPerSection=true) across admin guides.
            3. For any referenced KB-NNNNN, call get_kb_article(kbNumber) to read the complete resolution steps.
            4. Produce root cause, verified CLI/Prism remediation steps, and exact citations [Title / KB-NNNNN, section, chunk_id].
            """);

        return new ChatMessage(ChatRole.User, text);
    }

    [McpServerPrompt(Name = "nutanix_kb_lookup")]
    [Description("Retrieve and summarize a specific Nutanix KB article with actionable runbook steps.")]
    public static ChatMessage KbLookup([Description("Nutanix KB number (e.g., KB-12345 or 12345).")] string kbNumber)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kbNumber);
        string text = string.Create(
            CultureInfo.InvariantCulture,
            $"""
            Call get_kb_article(kbNumber="{kbNumber}") and summarize:
            1. Affected products and AOS/AHV/PC versions
            2. Symptoms and diagnostic commands (ncc, ncli, acli)
            3. Exact step-by-step resolution and caveats
            4. Cite KB-{kbNumber} directly.
            """);

        return new ChatMessage(ChatRole.User, text);
    }

    [McpServerPrompt(Name = "nutanix_architecture_design")]
    [Description("Design or validate a Nutanix cluster, Flow network, DR, or NDB architecture against official guides.")]
    public static ChatMessage ArchitectureDesign([Description("Architecture topic or requirement.")] string topic)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        string text = string.Create(
            CultureInfo.InvariantCulture,
            $"""
            Design a grounded Nutanix architecture for: {topic}

            Required steps:
            1. Call list_categories to identify relevant product domains.
            2. Call search_docs with dedupPerSection=true across relevant categories (topK=10).
            3. Use lookup_section on the most authoritative guide sections to verify limits and prerequisites.
            4. Present architecture recommendations, sizing/limits, and exact citations.
            """);

        return new ChatMessage(ChatRole.User, text);
    }
}
