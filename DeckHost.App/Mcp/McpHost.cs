using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using DeckHost.Core.Api;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeckHost.App.Mcp;

/// <summary>
/// <c>DeckHost --mcp &lt;app id&gt;</c>: a Model Context Protocol server on standard input and output, which AI apps such as Claude
/// Desktop and Claude Code start themselves. It has no window and does nothing on its own: each tool is a call to the
/// local API of the running DeckHost, so what the user allows that app there counts here too.
/// </summary>
internal static class McpHost
{
    public const string Argument = "--mcp";

    /// <summary>Serves until the AI app closes the connection.</summary>
    public static async Task<int> RunAsync(string? appId)
    {
        await using var transport = new StdioServerTransport("DeckHost", NullLoggerFactory.Instance);
        return await RunAsync(transport, LocalApiSettings.DefaultPath, appId, CancellationToken.None).ConfigureAwait(false);
    }

    internal static async Task<int> RunAsync(ITransport transport, string settingsPath, string? appId, CancellationToken cancellation)
    {
        using var client = new DeckHostApiClient(settingsPath, appId);
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "DeckHost", Version = AppInfo.Version },
            ServerInstructions = DeckTools.Instructions,
            ToolCollection = [.. new DeckTools(client).All().Select(ToMcp)],
        };
        await using var server = McpServer.Create(transport, options, NullLoggerFactory.Instance);

        // Tells DeckHost that the AI app has started it: Local API and AI shows when each app was last there.
        _ = client.CallAsync(HttpMethod.Get, "devices", cancellation: cancellation);
        await server.RunAsync(cancellation).ConfigureAwait(false);
        return 0;
    }

    private static McpServerTool ToMcp(DeckTool tool) => McpServerTool.Create(tool.Function, new McpServerToolCreateOptions
    {
        Name = tool.Name,
        Title = tool.Title,
        Description = tool.Function.Description,
        ReadOnly = tool.ReadOnly,
        Destructive = tool.ReadOnly ? null : tool.Destructive,
        OpenWorld = false,
    });
}
