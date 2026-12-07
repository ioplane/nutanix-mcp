using System.Text;
using NutanixMcp.Core.Models;
using NutanixMcp.Server.Mcp;
using NutanixMcp.Server.Services;

namespace NutanixMcp.Server.Protocols;

public static class HttpProtocolEndpoints
{
    public static void MapAll(WebApplication app, ServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);

        // 1. MCP Streamable HTTP
        app.MapMcp("/mcp");

        // 2. OpenAPI 3.2
        app.MapOpenApi("/openapi/v1.json");

        // 3. A2A v1.0
        app.MapGet("/.well-known/agent-card.json", async (HttpContext ctx, A2aProtocolHandler a2a, CancellationToken ct) =>
        {
            Uri baseUri = ResolveBaseUri(ctx, options);
            return Results.Ok(await a2a.BuildAgentCardAsync(baseUri, ct));
        })
        .WithName("GetA2aAgentCard")
        .WithTags("A2A");

        app.MapPost("/a2a/v1", async (HttpContext ctx, A2aProtocolHandler a2a, CancellationToken ct) =>
        {
            using StreamReader reader = new(ctx.Request.Body, Encoding.UTF8);
            string body = await reader.ReadToEndAsync(ct);
            string jsonResponse = await a2a.HandleJsonRpcAsync(body, ct);
            return Results.Content(jsonResponse, "application/json; charset=utf-8");
        })
        .WithName("InvokeA2aJsonRpc")
        .WithTags("A2A");

        // 4. llms.txt
        app.MapGet("/llms.txt", async (HttpContext ctx, IRagKnowledgeService svc, CancellationToken ct) =>
        {
            Uri baseUri = ResolveBaseUri(ctx, options);
            string md = await LlmsTxtGenerator.GenerateAsync(baseUri, svc, ct);
            return Results.Content(md, "text/plain; charset=utf-8");
        })
        .WithName("GetLlmsTxt")
        .WithTags("Discovery");

        // 5. REST API v1
        RouteGroupBuilder api = app.MapGroup("/api/v1").WithTags("Nutanix Knowledge API");

        api.MapPost("/search", async (SearchRequest? request, IRagKnowledgeService svc, CancellationToken ct) =>
        {
            if (request is null || string.IsNullOrWhiteSpace(request.Query))
            {
                return Results.Problem(
                    title: "Invalid search request",
                    detail: "Request body must contain a non-empty 'query' string.",
                    statusCode: StatusCodes.Status400BadRequest,
                    type: "https://httpstatuses.io/400");
            }

            if (request.Query.Trim().Length > RagKnowledgeService.MaxQueryLength)
            {
                return Results.Problem(
                    title: "Query too long",
                    detail: $"Query exceeds maximum length of {RagKnowledgeService.MaxQueryLength} characters.",
                    statusCode: StatusCodes.Status400BadRequest,
                    type: "https://httpstatuses.io/400");
            }

            return Results.Ok(await svc.SearchAsync(request, ct));
        })
        .WithName("SearchNutanixDocs");

        api.MapGet("/documents", async (string? category, string? product, string? version, int? limit, IRagKnowledgeService svc, CancellationToken ct) =>
        {
            IReadOnlyList<DocumentSummary> docs = await svc.ListDocumentsAsync(category, product, version, limit ?? 100, ct);
            return Results.Ok(new { count = docs.Count, documents = docs });
        })
        .WithName("ListNutanixDocuments");

        api.MapGet("/documents/{documentId}", async (string documentId, IRagKnowledgeService svc, CancellationToken ct) =>
        {
            DocumentSummary? doc = await svc.GetDocumentAsync(documentId, ct);
            return doc is not null
                ? Results.Ok(doc)
                : Results.Problem(
                    title: "Document not found",
                    detail: $"Document '{documentId}' was not found.",
                    statusCode: StatusCodes.Status404NotFound,
                    type: "https://httpstatuses.io/404");
        })
        .WithName("GetNutanixDocument");

        api.MapGet("/categories", async (IRagKnowledgeService svc, CancellationToken ct) =>
        {
            IReadOnlyList<CategoryCount> cats = await svc.ListCategoriesAsync(ct);
            return Results.Ok(new { count = cats.Count, categories = cats });
        })
        .WithName("ListNutanixCategories");

        api.MapGet("/sections", async (string documentId, string sectionTitle, IRagKnowledgeService svc, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(documentId) || string.IsNullOrWhiteSpace(sectionTitle))
            {
                return Results.Problem(
                    title: "Invalid section lookup",
                    detail: "Both 'documentId' and 'sectionTitle' query parameters are required.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            SectionLookupResult? sec = await svc.LookupSectionAsync(documentId, sectionTitle, ct);
            return sec is not null
                ? Results.Ok(sec)
                : Results.Problem(
                    title: "Section not found",
                    detail: $"Section '{sectionTitle}' in document '{documentId}' was not found.",
                    statusCode: StatusCodes.Status404NotFound);
        })
        .WithName("LookupNutanixSection");

        api.MapGet("/kb/{kbNumber}", async (string kbNumber, IRagKnowledgeService svc, CancellationToken ct) =>
        {
            if (!NutanixMcpTools.TryParseKbNumber(kbNumber, out int kb))
            {
                return Results.Problem(
                    title: "Invalid KB number",
                    detail: $"Could not parse KB number from '{kbNumber}'.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            KbArticleResult? article = await svc.GetKbArticleAsync(kb, ct);
            return article is not null
                ? Results.Ok(article)
                : Results.Problem(
                    title: "KB article not found",
                    detail: $"KB-{kb} was not found.",
                    statusCode: StatusCodes.Status404NotFound);
        })
        .WithName("GetNutanixKbArticle");

        api.MapGet("/status", async (IRagKnowledgeService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetStatusAsync(ct)))
            .WithName("GetNutanixStatus");

        // 6. Health & readiness
        app.MapGet("/healthz", () => Results.Ok(new { status = "ok" })).WithTags("Health");
        app.MapGet("/readyz", async (IRagKnowledgeService svc, CancellationToken ct) =>
        {
            CorpusStatusSnapshot status = await svc.GetStatusAsync(ct);
            return status.Healthy
                ? Results.Ok(new { status = "ready", documents = status.DocumentCount, chunks = status.ChunkCount, backend = status.ActiveSearchBackend })
                : Results.Problem(
                    title: "Corpus not ready",
                    detail: status.Reason ?? "PostgreSQL corpus is unavailable.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
        }).WithTags("Health");
    }

    private static Uri ResolveBaseUri(HttpContext ctx, ServerOptions options)
    {
        if (options.PublicBaseUri is not null)
        {
            return options.PublicBaseUri;
        }

        if (ctx.Request.Host.HasValue
            && Uri.TryCreate($"{ctx.Request.Scheme}://{ctx.Request.Host.Value}", UriKind.Absolute, out Uri? requestUri))
        {
            return requestUri;
        }

        return options.EffectiveBaseUri;
    }
}
