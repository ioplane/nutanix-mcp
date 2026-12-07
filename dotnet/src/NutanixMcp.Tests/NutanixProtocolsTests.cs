using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using NetArchTest.Rules;
using NutanixMcp.Core.Models;
using NutanixMcp.Core.Retrieval;
using NutanixMcp.Server.Mcp;
using NutanixMcp.Server.Protocols;
using NutanixMcp.Server.Services;
using Xunit;

namespace NutanixMcp.Tests;

public sealed class NutanixProtocolsTests
{
    private sealed class FakeKnowledgeService : IRagKnowledgeService
    {
        public Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
        {
            SearchHitDto hit = new(
                Rank: 1,
                ChunkId: "KB-10001:00001",
                DocumentId: "KB-10001",
                DocumentTitle: "AHV Virtual Switch VLAN Guide",
                DocumentSlug: "kb-10001",
                DocumentUrl: "https://portal.nutanix.com/kb/10001",
                Category: "kb",
                Product: "ahv",
                Version: "10.0",
                KbNumber: 10001,
                SectionTitle: "VLAN Configuration",
                PageStart: 1,
                PageEnd: 2,
                TextSha256: new string('a', 64),
                DenseScore: 0.91f,
                LexicalScore: 0.42f,
                FusedScore: 0.032f,
                Content: "Configure AHV virtual switches via Prism Central.",
                Citation: "AHV Virtual Switch VLAN Guide (KB-10001, VLAN Configuration, p.1-2, chunk=KB-10001:00001)");
            return Task.FromResult(new SearchResponse(
                request.Query,
                QueryExpander.Expand(request.Query),
                "PostgreSQL 18 + pgvector halfvec(512) Hybrid RRF",
                "http-openvino-ir-fp16",
                "Snowflake/snowflake-arctic-embed-l-v2.0",
                512,
                12.4,
                3.1,
                false,
                1,
                [hit],
                "Grounded evidence"));
        }

        public Task<SectionLookupResult?> LookupSectionAsync(string documentId, string sectionTitle, CancellationToken cancellationToken = default)
        {
            if (!string.Equals(documentId, "KB-10001", StringComparison.Ordinal))
            {
                return Task.FromResult<SectionLookupResult?>(null);
            }

            return Task.FromResult<SectionLookupResult?>(new SectionLookupResult(documentId, sectionTitle, 2, 1, 2, "Section body."));
        }

        public Task<IReadOnlyList<DocumentSummary>> ListDocumentsAsync(string? category = null, string? product = null, string? version = null, int limit = 100, CancellationToken cancellationToken = default)
        {
            DocumentSummary doc = new(
                "KB-10001", "kb-10001", "AHV Virtual Switch VLAN Guide", "https://portal.nutanix.com/kb/10001",
                "kb", "ahv", "10.0", "kb", 10001, ["ahv"], 2, 1, 2, new string('b', 64), DateTimeOffset.UnixEpoch);
            return Task.FromResult<IReadOnlyList<DocumentSummary>>([doc]);
        }

        public Task<IReadOnlyList<CategoryCount>> ListCategoriesAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<CategoryCount>>([new CategoryCount("kb", 10, 50)]);
        }

        public Task<DocumentSummary?> GetDocumentAsync(string documentId, CancellationToken cancellationToken = default)
        {
            if (!string.Equals(documentId, "KB-10001", StringComparison.Ordinal))
            {
                return Task.FromResult<DocumentSummary?>(null);
            }

            return Task.FromResult<DocumentSummary?>(new DocumentSummary(
                "KB-10001", "kb-10001", "AHV Virtual Switch VLAN Guide", "https://portal.nutanix.com/kb/10001",
                "kb", "ahv", "10.0", "kb", 10001, ["ahv"], 2, 1, 2, new string('b', 64), DateTimeOffset.UnixEpoch));
        }

        public Task<KbArticleResult?> GetKbArticleAsync(int kbNumber, CancellationToken cancellationToken = default)
        {
            if (kbNumber != 10001)
            {
                return Task.FromResult<KbArticleResult?>(null);
            }

            return Task.FromResult<KbArticleResult?>(new KbArticleResult(
                10001, "KB-10001", "AHV Virtual Switch VLAN Guide", "https://portal.nutanix.com/kb/10001",
                "kb", "ahv", "10.0", ["ahv"], 2, "KB full body."));
        }

        public Task<CorpusStatusSnapshot> GetStatusAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new CorpusStatusSnapshot(
                true, null, ServerIdentity.Name, ServerIdentity.Version, ".NET 11", "X64", "AVX-512F",
                "PostgreSQL 18 + pgvector halfvec(512) Hybrid RRF", "http-openvino-ir-fp16",
                "Snowflake/snowflake-arctic-embed-l-v2.0", 512, 7343, 247755,
                new string('c', 64), new string('d', 64), 1, 2, 2, DateTimeOffset.UnixEpoch,
                ["MCP", "A2A v1.0", "llms.txt", "OpenAPI 3.2"]));
        }
    }

    [Fact]
    public void QueryExpander_ExpandsNutanixAcronymsOnce()
    {
        string expanded = QueryExpander.Expand("AHV cluster with PC and AHV host");
        Assert.Contains("AHV (Acropolis Hypervisor)", expanded, StringComparison.Ordinal);
        Assert.Contains("PC (Prism Central)", expanded, StringComparison.Ordinal);
        Assert.Equal(1, expanded.Split("Acropolis Hypervisor").Length - 1);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("http://localhost:17456", true)]
    [InlineData("http://127.0.0.1:17456", true)]
    [InlineData("https://evil.example", false)]
    public void OriginGuard_EnforcesLoopbackOnly(string? origin, bool expected)
    {
        Assert.Equal(expected, OriginGuard.IsLocalOrigin(origin));
    }

    [Fact]
    public async Task McpTools_Resources_Prompts_A2a_And_LlmsTxt_WorkEndToEnd()
    {
        FakeKnowledgeService svc = new();
        NutanixMcpTools tools = new(svc);
        CancellationToken ct = TestContext.Current.CancellationToken;

        string searchJson = await tools.SearchDocsAsync("AHV VLAN", topK: 5, cancellationToken: ct);
        Assert.Contains("KB-10001:00001", searchJson, StringComparison.Ordinal);
        await Assert.ThrowsAsync<McpProtocolException>(async () => await tools.SearchDocsAsync(" ", cancellationToken: ct));

        string kbJson = await tools.GetKbArticleAsync("KB-10001", ct);
        Assert.Contains("KB full body.", kbJson, StringComparison.Ordinal);
        string kbNumericJson = await tools.GetKbArticleAsync("10001", ct);
        Assert.Contains("KB full body.", kbNumericJson, StringComparison.Ordinal);
        await Assert.ThrowsAsync<McpProtocolException>(async () => await tools.GetKbArticleAsync("KB-99999", ct));

        string secJson = await tools.LookupSectionAsync("KB-10001", "VLAN Configuration", ct);
        Assert.Contains("Section body.", secJson, StringComparison.Ordinal);

        NutanixMcpResources res = new(svc);
        TextResourceContents kbRes = Assert.IsType<TextResourceContents>(await res.GetKbResourceAsync("KB-10001", ct));
        Assert.Equal("nutanix://kb/10001", kbRes.Uri);

        ChatMessage prompt = NutanixMcpPrompts.Troubleshoot("CVM disk full", "10.0");
        Assert.Contains("get_kb_article", prompt.Text, StringComparison.Ordinal);

        A2aProtocolHandler a2a = new(svc);
        A2aAgentCard card = await a2a.BuildAgentCardAsync(new Uri("http://127.0.0.1:17456"), ct);
        Assert.Equal("1.0", card.ProtocolVersion);

        string sendResp = await a2a.HandleJsonRpcAsync(
            """{"jsonrpc":"2.0","id":1,"method":"message/send","params":{"message":{"parts":[{"text":"AHV VLAN"}]}}}""",
            ct);
        using JsonDocument doc = JsonDocument.Parse(sendResp);
        Assert.Equal(A2aProtocolHandler.StateCompleted, doc.RootElement.GetProperty("result").GetProperty("task").GetProperty("state").GetString());

        string llms = await LlmsTxtGenerator.GenerateAsync(new Uri("http://127.0.0.1:17456"), svc, ct);
        Assert.Contains("# nutanix-mcp", llms, StringComparison.Ordinal);
        Assert.Contains("/.well-known/agent-card.json", llms, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("KB-9373", true, 9373)]
    [InlineData("kb-9373", true, 9373)]
    [InlineData("KB9373", true, 9373)]
    [InlineData("9373", true, 9373)]
    [InlineData("  KB-9373  ", true, 9373)]
    [InlineData("", false, 0)]
    [InlineData("KB-0", false, 0)]
    [InlineData("-9373", false, 0)]
    [InlineData("not-a-kb", false, 0)]
    public void KbIdentifierParser_ParsesSupportedFormats(string input, bool expectedOk, int expectedNumber)
    {
        bool ok = KbIdentifierParser.TryParse(input, out int parsed);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedNumber, parsed);
    }

    [Fact]
    public void KbIdentifierParser_ResolvesFallbackFromDocumentId()
    {
        Assert.Equal(9373, KbIdentifierParser.Resolve(null, "KB-9373"));
        Assert.Equal(9373, KbIdentifierParser.Resolve(9373, "other-doc"));
        Assert.Null(KbIdentifierParser.Resolve(null, "ahv-admin-guide"));
    }

    [Fact]
    public void Architecture_CoreDoesNotDependOnServerOrNpgsql()
    {
        NetArchTest.Rules.TestResult result = Types.InAssembly(typeof(QueryExpander).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny("NutanixMcp.Server", "Npgsql")
            .GetResult();
        Assert.True(result.IsSuccessful);
    }
}
