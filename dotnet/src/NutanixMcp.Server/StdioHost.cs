using ModelContextProtocol.Server;
using NutanixMcp.Server.Mcp;
using NutanixMcp.Server.Services;

namespace NutanixMcp.Server;

public static class StdioHost
{
    public static async Task<int> RunAsync(ServerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        await using RagKnowledgeService knowledgeService = RagKnowledgeService.Initialize(options);
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(static consoleOptions =>
        {
            consoleOptions.LogToStandardErrorThreshold = LogLevel.Trace;
        });

        builder.Services.AddSingleton<IRagKnowledgeService>(knowledgeService);
        builder.Services
            .AddMcpServer(static mcpOptions =>
            {
                mcpOptions.ServerInfo = ServerIdentity.CreateImplementation();
                mcpOptions.ServerInstructions = ServerIdentity.Instructions;
            })
            .WithStdioServerTransport()
            .WithToolsFromAssembly(typeof(NutanixMcpTools).Assembly)
            .WithResourcesFromAssembly(typeof(NutanixMcpResources).Assembly)
            .WithPromptsFromAssembly(typeof(NutanixMcpPrompts).Assembly);

        using IHost host = builder.Build();
        await host.RunAsync(cancellationToken);
        return 0;
    }
}
