using NutanixMcp.Server.Mcp;
using NutanixMcp.Server.Services;

namespace NutanixMcp.Server;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        ServerOptions options = ServerOptions.Parse(args);
        if (options.ShowHelp)
        {
            PrintHelp();
            return 0;
        }

        if (string.IsNullOrWhiteSpace(options.PostgresConnection))
        {
            await Console.Error.WriteLineAsync("Error: --pg-connection or RAG_PG_CONNECTION is required.");
            return 2;
        }

        return string.Equals(options.Transport, ServerOptions.TransportStdio, StringComparison.OrdinalIgnoreCase)
            ? await StdioHost.RunAsync(options)
            : await HttpHost.RunAsync(options);
    }

    private static void PrintHelp()
    {
        Console.WriteLine($"{ServerIdentity.Name} v{ServerIdentity.Version} — Multi-Protocol Agent RAG Server");
        Console.WriteLine("Protocols: MCP (stdio & /mcp), A2A v1.0 (/.well-known/agent-card.json & /a2a/v1), /llms.txt, OpenAPI 3.2 (/openapi/v1.json), REST (/api/v1/*)");
        Console.WriteLine("Options: --transport http|stdio, --pg-connection <conn>, --embedder-url <url>, --bind <ip>, --port <port>, --public-url <url>, --tenant <id>");
    }
}
