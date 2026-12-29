using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace ThemeEditor.Mcp;

public static class ThemeToolsRegistration
{
    /// <summary>Adds an MCP server with the theme tools. The caller picks the transport.</summary>
    public static IMcpServerBuilder AddThemeTools(this IServiceCollection services, ThemeFolders folders)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(folders);
        services.AddSingleton<ThemeStudio>();

        return services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = "lcd4linux-themes",
                    Title = "lcd4linux theme editor",
                    Version = typeof(ThemeTools).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0",
                };
                options.ServerInstructions = Guide.Instructions;
            })
            .WithTools<ThemeTools>()
            .WithRequestFilters(filters => filters.AddCallToolFilter(next => async (request, cancel) =>
            {
                try
                {
                    return await next(request, cancel);
                }
                catch (Exception ex) when (ex is not (McpException or OperationCanceledException))
                {
                    // Without this the client only hears that something went wrong. The model can fix a wrong
                    // argument or name, but only when it is told what it was.
                    return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = ex.Message }] };
                }
            }));
    }
}
