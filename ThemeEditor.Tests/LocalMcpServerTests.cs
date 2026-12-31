using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ModelContextProtocol.Client;
using ThemeEditor.Models;
using ThemeEditor.ViewModels;
using ThemeEditor.Views;
using Xunit;

namespace ThemeEditor.Tests
{
    /// <summary>The desktop editor's own MCP server, and the switch for it.</summary>
    public sealed class LocalMcpServerTests : IDisposable
    {
        private readonly McpTestData _data = new();

        public void Dispose() => _data.Dispose();

        private string SettingsPath => Path.Combine(_data.Root, "settings", "mcp.json");

        private McpViewModel Switch() => new(SettingsPath) { Port = FreePort() };

        private static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private string Token => McpSettings.Load(SettingsPath).Token;

        private static async Task<HttpStatusCode> List(string address, string? token, string? origin = null)
        {
            using var client = new HttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, address);
            request.Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json");
            request.Headers.Accept.ParseAdd("application/json, text/event-stream");
            if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (origin != null) request.Headers.Add("Origin", origin);
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        [Fact]
        public async Task ItIsOffUntilTurnedOn()
        {
            var mcp = Switch();
            mcp.ChooseDataDir(_data.DataDir);
            await mcp.RestoreAsync();
            Assert.False(mcp.IsOn);
            Assert.False(File.Exists(SettingsPath));
            await Assert.ThrowsAsync<HttpRequestException>(() => List(mcp.Address, null));
        }

        [Fact]
        public async Task AClientMakesAThemeUntilItIsTurnedOff()
        {
            var mcp = Switch();
            mcp.ChooseDataDir(_data.DataDir);
            await mcp.ToggleCommand.ExecuteAsync(null);
            Assert.Null(mcp.Error);
            Assert.True(mcp.IsOn);

            var options = new HttpClientTransportOptions
            {
                Endpoint = new Uri(mcp.Address),
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + Token },
            };
            await using (var client = await McpClient.CreateAsync(new HttpClientTransport(options)))
            {
                await client.CallToolAsync("create_theme", new Dictionary<string, object?> { ["name"] = "FromAnAgent", ["orientation"] = "portrait" });
                await client.CallToolAsync("save_theme", new Dictionary<string, object?> { ["name"] = "FromAnAgent" });
            }
            Assert.NotEmpty(Directory.GetFiles(_data.PathOf("themes/FromAnAgent"), "*.conf"));

            await mcp.ToggleCommand.ExecuteAsync(null);
            Assert.False(mcp.IsOn);
            await Assert.ThrowsAsync<HttpRequestException>(() => List(mcp.Address, Token));
        }

        [Fact]
        public async Task ItNeedsTheTokenAndRefusesWebPages()
        {
            var mcp = Switch();
            mcp.ChooseDataDir(_data.DataDir);
            await mcp.ToggleCommand.ExecuteAsync(null);
            Assert.Contains(Token, mcp.Command);
            Assert.Contains(mcp.Address, mcp.Command);

            Assert.Equal(HttpStatusCode.OK, await List(mcp.Address, Token));
            Assert.Equal(HttpStatusCode.Unauthorized, await List(mcp.Address, null));
            Assert.Equal(HttpStatusCode.Unauthorized, await List(mcp.Address, "wrong"));
            Assert.Equal(HttpStatusCode.Forbidden, await List(mcp.Address, Token, "http://evil.example"));
            await mcp.ToggleCommand.ExecuteAsync(null);
        }

        [Fact]
        public async Task OnlyThisComputerCanConnect()
        {
            var mcp = Switch();
            mcp.ChooseDataDir(_data.DataDir);
            await mcp.ToggleCommand.ExecuteAsync(null);
            var listeners = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Where(e => e.Port == mcp.Port).ToList();
            Assert.All(listeners, e => Assert.True(IPAddress.IsLoopback(e.Address), e.ToString()));
            Assert.NotEmpty(listeners);
            await mcp.ToggleCommand.ExecuteAsync(null);
        }

        [Fact]
        public async Task ItComesBackOnWithTheSameTokenTheNextTime()
        {
            var first = Switch();
            first.ChooseDataDir(_data.DataDir);
            await first.ToggleCommand.ExecuteAsync(null);
            var command = first.Command;
            // The editor closes without turning it off, which only leaves the setting.
            var saved = File.ReadAllText(SettingsPath);
            await first.ToggleCommand.ExecuteAsync(null);
            File.WriteAllText(SettingsPath, saved);

            var second = new McpViewModel(SettingsPath);
            await second.RestoreAsync();
            Assert.True(second.IsOn);
            Assert.Equal(command, second.Command);
            await second.ToggleCommand.ExecuteAsync(null);

            var third = new McpViewModel(SettingsPath);
            await third.RestoreAsync();
            Assert.False(third.IsOn);
            Assert.Equal(command, third.Command);
        }

        [Fact]
        public async Task ItSaysWhyItCannotBeTurnedOn()
        {
            var mcp = Switch();
            await mcp.ToggleCommand.ExecuteAsync(null);
            Assert.Contains("Choose the folder", mcp.Error);

            mcp.ChooseDataDir(_data.Pictures);
            await mcp.ToggleCommand.ExecuteAsync(null);
            Assert.Contains("no themes folder", mcp.Error);

            using var taken = new TcpListener(IPAddress.Loopback, mcp.Port);
            taken.Start();
            mcp.ChooseDataDir(_data.DataDir);
            await mcp.ToggleCommand.ExecuteAsync(null);
            Assert.Contains($"Port {mcp.Port} can't be used", mcp.Error);
            Assert.False(mcp.IsOn);
            Assert.False(File.Exists(SettingsPath));
        }

        [Fact]
        public void TheFolderComesFromTheOpenThemeOrTheThemesFolderItself()
        {
            var mcp = Switch();
            mcp.SuggestDataDir(Path.Combine(_data.Root, "outside", "dpf_secret.conf"));
            Assert.Null(mcp.DataDir);
            mcp.SuggestDataDir(_data.PathOf(McpTestData.SampleConfig));
            Assert.Equal(_data.DataDir, mcp.DataDir);
            mcp.ChooseDataDir(_data.PathOf("themes") + Path.DirectorySeparatorChar);
            Assert.Equal(_data.DataDir, mcp.DataDir);
        }

        [Fact]
        public async Task TheSettingsAreForTheirOwnerOnlyAndADamagedFileIsReplaced()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, "{ \"Enabled\": true, \"Token\": \"\" }");
            var mcp = Switch();
            await mcp.RestoreAsync();
            Assert.False(mcp.IsOn);

            mcp.ChooseDataDir(_data.DataDir);
            await mcp.ToggleCommand.ExecuteAsync(null);
            Assert.True(Token.Length >= 32);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(SettingsPath));
            await mcp.ToggleCommand.ExecuteAsync(null);
        }

        [AvaloniaFact]
        public async Task TheDialogTurnsItOnAndShowsTheCommand()
        {
            var mcp = Switch();
            mcp.ChooseDataDir(_data.DataDir);
            var dialog = new McpDialog { DataContext = mcp };
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.FindControl<TextBox>("CommandText")!.IsEffectivelyVisible);
            Assert.Equal("Turn on", dialog.FindControl<Button>("Toggle")!.Content);

            await mcp.ToggleCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.FindControl<TextBox>("CommandText")!.IsEffectivelyVisible);
            Assert.Equal(mcp.Command, dialog.FindControl<TextBox>("CommandText")!.Text);
            Assert.Equal("Turn off", dialog.FindControl<Button>("Toggle")!.Content);

            await mcp.ToggleCommand.ExecuteAsync(null);
            dialog.Close();
        }
    }
}
