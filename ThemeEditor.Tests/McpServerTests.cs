using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SkiaSharp;
using ThemeEditor.Mcp;
using ThemeEditor.Web;
using Xunit;

namespace ThemeEditor.Tests
{
    /// <summary>The MCP servers as a client sees them: the real program over stdio, and the web server over HTTP.</summary>
    public sealed class McpServerTests : IDisposable
    {
        private const string Password = "test-password";

        private static readonly string[] Tools =
        {
            "create_theme", "describe_widgets", "discard_changes", "draw_background", "edit_theme", "import_picture",
            "list_files", "list_themes", "preview_theme", "read_theme", "save_theme",
        };

        /// <summary>The stdio server, built in the same configuration as these tests.</summary>
        private static readonly string Program = Path.Combine(ConfigDocumentTests.RepoRoot, "ThemeEditor.Mcp",
            Path.GetRelativePath(Path.Combine(ConfigDocumentTests.RepoRoot, "ThemeEditor.Tests"), AppContext.BaseDirectory), "ThemeEditor.Mcp.dll");

        private readonly McpTestData _data = new();

        public void Dispose() => _data.Dispose();

        private static string TextOf(CallToolResult result) => string.Join('\n', result.Content.OfType<TextContentBlock>().Select(t => t.Text));

        private static async Task<CallToolResult> Call(McpClient client, string tool, object? arguments = null)
        {
            var values = arguments?.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(arguments));
            return await client.CallToolAsync(tool, values);
        }

        /// <summary>Makes and saves a theme, looking at what each call returns.</summary>
        private async Task MakeATheme(McpClient client)
        {
            Assert.Equal(Tools, (await client.ListToolsAsync()).Select(t => t.Name).Order(StringComparer.Ordinal));
            Assert.Contains("save_theme", client.ServerInstructions);
            Assert.Contains("GraphicBar", TextOf(await Call(client, "describe_widgets")));

            var created = await Call(client, "create_theme", new { name = "FromClient", orientation = "portrait" });
            Assert.NotEqual(true, created.IsError);
            Assert.NotEqual(true, (await Call(client, "draw_background", new
            {
                name = "FromClient",
                shapes = new[] { new { type = "rect", width = 320, height = 480, fill = "000080" } },
            })).IsError);

            var edited = await Call(client, "edit_theme", new
            {
                name = "FromClient",
                steps = new object[]
                {
                    new { op = "add", className = "GraphicBar", name = "Load", row = 11, col = 11, width = 100, height = 20, properties = new { color = "'ff0000'" } },
                },
            });
            Assert.NotEqual(true, edited.IsError);
            Assert.Contains("No problems found", TextOf(edited));

            var preview = await Call(client, "preview_theme", new { name = "FromClient", level = 100, scale = 1 });
            var image = Assert.Single(preview.Content.OfType<ImageContentBlock>());
            Assert.Equal("image/png", image.MimeType);
            using (var bitmap = SKBitmap.Decode(image.DecodedData.ToArray()))
            {
                Assert.Equal((320, 480), (bitmap.Width, bitmap.Height));
                Assert.Equal(SKColors.Red, bitmap.GetPixel(100, 20));
                Assert.Equal(new SKColor(0, 0, 128), bitmap.GetPixel(200, 200));
            }

            // What went wrong has to reach the model, or it can't fix it.
            var failed = await Call(client, "edit_theme", new { name = "FromClient", steps = new[] { new { op = "move", widget = "Nope", row = 1 } } });
            Assert.True(failed.IsError);
            Assert.Contains("Step 1 (move) failed", TextOf(failed));
            var wrongType = await Call(client, "edit_theme", new { name = "FromClient", steps = new[] { new { op = "move", row = "ten" } } });
            Assert.True(wrongType.IsError);
            Assert.Contains("row", TextOf(wrongType));
            Assert.True((await Call(client, "read_theme", new { name = "../../outside" })).IsError);
            Assert.True((await Call(client, "import_picture", new { name = "FromClient", picture = "../outside/secret.png" })).IsError);

            var saved = await Call(client, "save_theme", new { name = "FromClient" });
            Assert.NotEqual(true, saved.IsError);
            Assert.Contains("not on any display", TextOf(saved));
            Assert.True(File.Exists(_data.PathOf("themes/FromClient/dpf_fromclient.conf")));

            await Call(client, "edit_theme", new { name = "FromClient", steps = new[] { new { op = "move", widget = "Load", row = 50 } } });
            var again = await Call(client, "save_theme", new { name = "FromClient" });
            Assert.True(again.IsError);
            Assert.Contains("overwrite", TextOf(again));
        }

        [Fact]
        public async Task TheStdioServerMakesATheme()
        {
            var errors = new List<string>();
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "test",
                Command = "dotnet",
                Arguments = [Program, "--data-dir", _data.DataDir, "--pictures", _data.Pictures],
                StandardErrorLines = line => { lock (errors) errors.Add(line); },
            });
            await using var client = await McpClient.CreateAsync(transport);

            await MakeATheme(client);
            var imported = await Call(client, "import_picture", new { name = "FromClient", picture = "photo.png" });
            Assert.NotEqual(true, imported.IsError);
        }

        [Fact]
        public async Task StdoutOnlyCarriesTheProtocol()
        {
            var info = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                ArgumentList = { Program, "--data-dir", _data.DataDir },
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                Environment = { ["Logging__LogLevel__Default"] = "Trace" },
            };
            using var process = System.Diagnostics.Process.Start(info)!;
            var stderr = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""");
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await process.StandardInput.WriteLineAsync("this is not json");
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_themes","arguments":{}}}""");

            var lines = new List<string>();
            while (!lines.Any(l => l.Contains("\"id\":2")))
                lines.Add(await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)) ?? throw new EndOfStreamException(await stderr));
            process.StandardInput.Close();
            lines.AddRange((await process.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(30))).Split('\n', StringSplitOptions.RemoveEmptyEntries));
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));

            Assert.All(lines, l => Assert.Equal("2.0", System.Text.Json.JsonDocument.Parse(l).RootElement.GetProperty("jsonrpc").GetString()));
            Assert.Contains("Sample", lines.Single(l => l.Contains("\"id\":2")));
        }

        private WebApplicationFactory<EditorOptions> Web(bool on = true, string password = Password) =>
            new WebApplicationFactory<EditorOptions>().WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ThemeEditor:DataDir", _data.DataDir);
                builder.UseSetting("ThemeEditor:ConfigFile", Path.Combine(_data.Root, "etc", "lcd4linux.conf"));
                builder.UseSetting("ThemeEditor:Password", password);
                builder.UseSetting("ThemeEditor:Daemon", "None");
                if (on) builder.UseSetting("ThemeEditor:Mcp", "true");
            });

        private static async Task<HttpStatusCode> List(HttpClient client, AuthenticationHeaderValue? signIn, string? origin = null, string path = "/mcp")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            request.Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json");
            request.Headers.Accept.ParseAdd("application/json, text/event-stream");
            request.Headers.Authorization = signIn;
            if (origin != null) request.Headers.Add("Origin", origin);
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        private static AuthenticationHeaderValue Bearer(string password) => new("Bearer", password);

        private static AuthenticationHeaderValue Basic(string password) =>
            new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:" + password)));

        [Fact]
        public async Task TheWebServerMakesAThemeAndDoesNotApplyIt()
        {
            using var web = Web();
            using var http = web.CreateClient();
            http.DefaultRequestHeaders.Authorization = Bearer(Password);
            await using var client = await McpClient.CreateAsync(new HttpClientTransport(
                new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, McpEndpoint.Path) }, http));

            await MakeATheme(client);
            Assert.False(Directory.Exists(Path.Combine(_data.Root, "etc")));
        }

        [Fact]
        public async Task TheEndpointIsOffByDefault()
        {
            using var web = Web(on: false);
            using var client = web.CreateClient();
            Assert.Equal(HttpStatusCode.NotFound, await List(client, Bearer(Password)));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task TheWebPageKnowsWhetherItIsOn(bool on)
        {
            using var web = Web(on);
            using var client = web.CreateClient();
            var status = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/status");
            Assert.Equal(on, status.GetProperty("mcp").GetBoolean());
        }

        [Fact]
        public async Task TheEndpointNeedsThePassword()
        {
            using var web = Web();
            using var client = web.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, await List(client, null));
            Assert.Equal(HttpStatusCode.Unauthorized, await List(client, Bearer("wrong")));
            Assert.Equal(HttpStatusCode.Unauthorized, await List(client, Basic("wrong")));
            Assert.Equal(HttpStatusCode.Unauthorized, await List(client, null, path: "/MCP"));
            Assert.Equal(HttpStatusCode.Unauthorized, await List(client, null, path: "/mcp/"));
            Assert.Equal(HttpStatusCode.OK, await List(client, Bearer(Password)));
            Assert.Equal(HttpStatusCode.OK, await List(client, Basic(Password)));
        }

        [Fact]
        public async Task WithoutAPasswordTheEndpointRefusesEveryone()
        {
            using var web = Web(password: "");
            using var client = web.CreateClient();
            Assert.Equal(HttpStatusCode.Forbidden, await List(client, null));
            Assert.Equal(HttpStatusCode.Forbidden, await List(client, new AuthenticationHeaderValue("Bearer")));
        }

        [Theory]
        [InlineData("http://localhost", HttpStatusCode.OK)]
        [InlineData("http://evil.example", HttpStatusCode.Forbidden)]
        [InlineData("null", HttpStatusCode.Forbidden)]
        public async Task PagesOnOtherSitesAreRefused(string origin, HttpStatusCode expected)
        {
            using var web = Web();
            using var client = web.CreateClient();
            Assert.Equal(expected, await List(client, Bearer(Password), origin));
        }

        [Fact]
        public async Task ABearerTokenOnlyWorksForMcp()
        {
            using var web = Web();
            using var client = web.CreateClient();
            client.DefaultRequestHeaders.Authorization = Bearer(Password);
            using var response = await client.PostAsync("/api/auth", null);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }
}
