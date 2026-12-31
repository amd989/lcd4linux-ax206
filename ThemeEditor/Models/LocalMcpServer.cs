using System;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ThemeEditor.Mcp;

namespace ThemeEditor.Models
{
    /// <summary>The theme tools for MCP clients on this computer, for as long as the editor is open.</summary>
    public sealed class LocalMcpServer : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private LocalMcpServer(WebApplication app) => _app = app;

        /// <summary>Starts serving. Throws an <see cref="System.IO.IOException"/> when the port is taken.</summary>
        public static async Task<LocalMcpServer> StartAsync(McpSettings settings)
        {
            // Empty, so that no environment variable or appsettings.json can open it to the network.
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
            builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, settings.Port));
            builder.Services.AddLogging();
            builder.Services.AddRouting();
            McpEndpoint.AddServices(builder.Services, new ThemeFolders(settings.DataDir!));

            var app = builder.Build();
            McpEndpoint.Map(app, context => McpEndpoint.HasToken(context.Request.Headers.Authorization.ToString(), settings.Token)
                ? null
                : Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Wrong or missing token"));
            try
            {
                await app.StartAsync();
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
            return new LocalMcpServer(app);
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }
}
