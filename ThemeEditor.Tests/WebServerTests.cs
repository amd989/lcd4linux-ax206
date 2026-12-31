using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using SkiaSharp;
using ThemeEditor.Web;
using Xunit;

namespace ThemeEditor.Tests
{
    /// <summary>
    /// Runs the web server in memory against the repository's themes and a
    /// throwaway config folder.
    /// </summary>
    public sealed class WebServerTests : IDisposable
    {
        private const string Password = "test-password";
        private readonly string _etc = Path.Combine(Path.GetTempPath(), "lcd4linux-web-" + Guid.NewGuid().ToString("N"));
        private readonly List<IDisposable> _servers = new();

        private string ConfigFile => Path.Combine(_etc, "lcd4linux.conf");
        private string MarkerFile => Path.Combine(_etc, ".current-theme");

        private static string ThemeFile(string name) =>
            Directory.GetFiles(Path.Combine(ConfigDocumentTests.RepoRoot, "themes", name), "*.conf").Order(StringComparer.Ordinal).First();

        private HttpClient Server(string? password = Password, string daemon = "None", string? restartCommand = null, bool signedIn = true)
        {
            var factory = new WebApplicationFactory<EditorOptions>().WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ThemeEditor:DataDir", ConfigDocumentTests.RepoRoot);
                builder.UseSetting("ThemeEditor:ConfigFile", ConfigFile);
                builder.UseSetting("ThemeEditor:Password", password ?? "");
                builder.UseSetting("ThemeEditor:Daemon", daemon);
                if (restartCommand != null) builder.UseSetting("ThemeEditor:RestartCommand", restartCommand);
            });
            _servers.Add(factory);
            var client = factory.CreateClient();
            if (signedIn && password != null)
                client.DefaultRequestHeaders.Authorization = Basic("admin", password);
            return client;
        }

        private static AuthenticationHeaderValue Basic(string user, string password) =>
            new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));

        public void Dispose()
        {
            foreach (var server in _servers) server.Dispose();
            if (Directory.Exists(_etc)) Directory.Delete(_etc, recursive: true);
        }

        [Fact]
        public async Task ListsTheShippedThemes()
        {
            using var client = Server();
            var themes = await client.GetFromJsonAsync<JsonElement>("/api/themes");

            var cyberdeck = themes.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "Cyberdeck");
            Assert.Equal("themes/Cyberdeck/dpf_cyberdeck.conf", cyberdeck.GetProperty("file").GetString());
            Assert.False(cyberdeck.GetProperty("active").GetBoolean());
        }

        [Fact]
        public async Task RendersAThemePreviewAsPng()
        {
            using var client = Server();
            using var response = await client.GetAsync("/api/themes/Cyberdeck/preview.png?level=40");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
            using var bitmap = SKBitmap.Decode(await response.Content.ReadAsByteArrayAsync());
            Assert.Equal((480, 320), (bitmap.Width, bitmap.Height));
        }

        [Theory]
        [InlineData("/api/themes/NoSuchTheme/preview.png")]
        [InlineData("/api/themes/NoSuchTheme/source")]
        [InlineData("/api/themes/..%2F..%2Fetc/source")]
        [InlineData("/api/active/preview.png")]
        public async Task UnknownThingsAreNotFound(string path)
        {
            using var client = Server();
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task WithoutAPasswordTheServerIsReadOnly()
        {
            using var client = Server(password: null);

            var status = await client.GetFromJsonAsync<JsonElement>("/api/status");
            Assert.False(status.GetProperty("editing").GetBoolean());
            Assert.False(status.GetProperty("mcp").GetBoolean());

            using var apply = await client.PostAsJsonAsync("/api/active/apply", new { theme = "Cyberdeck" });
            Assert.Equal(HttpStatusCode.Forbidden, apply.StatusCode);
            using var source = await client.GetAsync("/api/active/source");
            Assert.Equal(HttpStatusCode.Forbidden, source.StatusCode);
            Assert.False(File.Exists(ConfigFile));

            // Browsing still works.
            using var themes = await client.GetAsync("/api/themes");
            Assert.Equal(HttpStatusCode.OK, themes.StatusCode);
        }

        [Theory]
        [InlineData(false, null)]
        [InlineData(true, "wrong")]
        public async Task EditingNeedsTheRightPassword(bool sendHeader, string? password)
        {
            using var client = Server(signedIn: false);
            if (sendHeader) client.DefaultRequestHeaders.Authorization = Basic("admin", password!);

            using var apply = await client.PostAsJsonAsync("/api/active/apply", new { theme = "Cyberdeck" });
            Assert.Equal(HttpStatusCode.Unauthorized, apply.StatusCode);
            // No browser login prompt: the page asks for the password itself.
            Assert.Empty(apply.Headers.WwwAuthenticate);
            Assert.False(File.Exists(ConfigFile));
        }

        [Fact]
        public async Task ApplyInstallsTheThemeLikeTheCommandLineTool()
        {
            using var client = Server();
            using var response = await client.PostAsJsonAsync("/api/active/apply", new { theme = "Cyberdeck" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            Assert.Equal(File.ReadAllBytes(ThemeFile("Cyberdeck")), File.ReadAllBytes(ConfigFile));
            Assert.Equal("Cyberdeck\n", File.ReadAllText(MarkerFile));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(ConfigFile));

            var status = await client.GetFromJsonAsync<JsonElement>("/api/status");
            Assert.Equal("Cyberdeck", status.GetProperty("active").GetProperty("theme").GetString());
            Assert.False(status.GetProperty("active").GetProperty("modified").GetBoolean());

            using var preview = await client.GetAsync("/api/active/preview.png");
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        }

        [Fact]
        public async Task EditingTheLiveConfigIsLosslessAndBackedUpOnTheNextApply()
        {
            using var client = Server();
            (await client.PostAsJsonAsync("/api/active/apply", new { theme = "Cyberdeck" })).EnsureSuccessStatusCode();
            // Make sure the edit is newer than the marker on file systems with coarse timestamps.
            File.SetLastWriteTimeUtc(MarkerFile, DateTime.UtcNow.AddMinutes(-1));

            var text = await client.GetStringAsync("/api/active/source");
            var edited = "# changed in the browser\n" + text;
            using (var save = await client.PutAsJsonAsync("/api/active/source", new { text = edited, restart = false }))
                Assert.Equal(HttpStatusCode.OK, save.StatusCode);

            var expected = Encoding.UTF8.GetBytes("# changed in the browser\n").Concat(File.ReadAllBytes(ThemeFile("Cyberdeck")));
            Assert.Equal(expected, File.ReadAllBytes(ConfigFile));

            var status = await client.GetFromJsonAsync<JsonElement>("/api/status");
            Assert.True(status.GetProperty("active").GetProperty("modified").GetBoolean());

            // Applying another theme keeps the edited config as a backup.
            var result = await client.PostAsJsonAsync("/api/active/apply", new { theme = "SimpleBlue" });
            var backup = (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("backup").GetString();
            Assert.NotNull(backup);
            Assert.Equal(expected, File.ReadAllBytes(backup!));
            Assert.Equal(File.ReadAllBytes(ThemeFile("SimpleBlue")), File.ReadAllBytes(ConfigFile));
        }

        [Fact]
        public async Task ReapplyingTheSameThemeMakesNoBackup()
        {
            using var client = Server();
            (await client.PostAsJsonAsync("/api/active/apply", new { theme = "Cyberdeck" })).EnsureSuccessStatusCode();
            var result = await client.PostAsJsonAsync("/api/active/apply", new { theme = "Cyberdeck" });

            var json = await result.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(JsonValueKind.Null, json.GetProperty("backup").ValueKind);
            Assert.Single(Directory.GetFiles(_etc, "lcd4linux.conf*"));
        }

        [Fact]
        public async Task ApplyKeepsThePortAndOrientationOfTheDisplay()
        {
            Directory.CreateDirectory(_etc);
            File.WriteAllText(ConfigFile, UpsideDownOnPort5("SimpleBlue"));

            using var client = Server();
            (await client.PostAsJsonAsync("/api/active/apply", new { theme = "SimpleRed" })).EnsureSuccessStatusCode();

            Assert.Equal(UpsideDownOnPort5("SimpleRed"), File.ReadAllText(ConfigFile));
            var status = await client.GetFromJsonAsync<JsonElement>("/api/status");
            Assert.False(status.GetProperty("active").GetProperty("modified").GetBoolean());

            // The same theme again changes nothing, so there is nothing to back up.
            var again = await client.PostAsJsonAsync("/api/active/apply", new { theme = "SimpleRed" });
            Assert.Equal(JsonValueKind.Null, (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("backup").ValueKind);
        }

        private static string UpsideDownOnPort5(string theme) =>
            File.ReadAllText(ThemeFile(theme)).Replace("'usb0'", "'usb:1-5'").Replace("\n    Orientation 1", "\n    Orientation 3");

        [Fact]
        public async Task TwoBackupsInTheSameSecondAreBothKept()
        {
            Directory.CreateDirectory(_etc);
            using var client = Server();
            var contents = new List<string>();
            var backups = new List<string>();
            for (int i = 0; i < 4; i++)
            {
                contents.Add($"# mine {i}\n" + File.ReadAllText(ThemeFile("SimpleBlue")));
                File.WriteAllText(ConfigFile, contents[i]);
                using var result = await client.PostAsJsonAsync("/api/active/apply", new { theme = "SimpleBlue" });
                backups.Add((await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("backup").GetString()!);
            }
            Assert.Equal(contents, backups.Select(File.ReadAllText));
        }

        [Fact]
        public async Task RestartRunsTheConfiguredCommand()
        {
            using var client = Server(daemon: "Command", restartCommand: "echo restarted-by-test");

            var result = await (await client.PostAsync("/api/daemon/restart", null)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(result.GetProperty("ok").GetBoolean());

            var log = await client.GetFromJsonAsync<string[]>("/api/daemon/log");
            Assert.Contains(log!, line => line.Contains("restarted-by-test") && !line.Contains("$ echo"));
        }

        [Fact]
        public async Task AFailingRestartCommandIsReported()
        {
            using var client = Server(daemon: "Command", restartCommand: "exit 3");

            var result = await (await client.PostAsync("/api/daemon/restart", null)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(result.GetProperty("ok").GetBoolean());
            Assert.Contains("code 3", result.GetProperty("message").GetString());
        }

        [Fact]
        public async Task ThePageIsServedWithAStrictContentSecurityPolicy()
        {
            using var client = Server();
            using var response = await client.GetAsync("/");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("<title>LCD4Linux</title>", await response.Content.ReadAsStringAsync());
            Assert.Contains("default-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
        }

        [Theory]
        [InlineData("admin:secret", true)]
        [InlineData(":secret", true)]
        [InlineData("admin:secret2", false)]
        [InlineData("admin:", false)]
        [InlineData("secret", false)]
        public void BasicAuthAcceptsAnyUserNameWithThePassword(string credentials, bool accepted)
        {
            var header = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials));
            Assert.Equal(accepted, EditorAuth.HasPassword(header, "secret"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("Bearer secret")]
        [InlineData("Basic not-base64!")]
        public void MalformedAuthorizationIsRejected(string header) =>
            Assert.False(EditorAuth.HasPassword(header, "secret"));
    }
}
