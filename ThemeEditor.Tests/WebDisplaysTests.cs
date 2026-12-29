using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ThemeEditor.Models;
using ThemeEditor.Web;
using Xunit;

namespace ThemeEditor.Tests
{
    /// <summary>The web server with more than one display.</summary>
    public sealed class WebDisplaysTests : IDisposable
    {
        private readonly string _etc = Path.Combine(Path.GetTempPath(), "lcd4linux-displays-" + Guid.NewGuid().ToString("N"));
        private readonly List<IDisposable> _servers = new();

        private string MainConfig => Path.Combine(_etc, "lcd4linux.conf");
        private string ConfigOf(string display) => Path.Combine(_etc, "displays", display, "lcd4linux.conf");
        private string UsbDevices => Path.Combine(_etc, "usb");

        private static string ThemeText(string name, string port = "usb0") =>
            File.ReadAllText(Directory.GetFiles(Path.Combine(ConfigDocumentTests.RepoRoot, "themes", name), "*.conf").Single())
                .Replace("'usb0'", $"'{port}'");

        private HttpClient Server(string daemon = "None", bool signedIn = true, params (string Name, string Value)[] settings)
        {
            var factory = new WebApplicationFactory<EditorOptions>().WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ThemeEditor:DataDir", ConfigDocumentTests.RepoRoot);
                builder.UseSetting("ThemeEditor:ConfigFile", MainConfig);
                builder.UseSetting("ThemeEditor:UsbDevicesDir", UsbDevices);
                builder.UseSetting("ThemeEditor:Lcd4LinuxPath", Path.Combine(_etc, "no-lcd4linux-here"));
                builder.UseSetting("ThemeEditor:Password", "secret");
                builder.UseSetting("ThemeEditor:Daemon", daemon);
                foreach (var (name, value) in settings) builder.UseSetting("ThemeEditor:" + name, value);
            });
            _servers.Add(factory);
            var client = factory.CreateClient();
            if (signedIn)
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":secret")));
            return client;
        }

        private void WriteMain(string text)
        {
            Directory.CreateDirectory(_etc);
            File.WriteAllText(MainConfig, text);
        }

        private void WriteDisplay(string name, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigOf(name))!);
            File.WriteAllText(ConfigOf(name), text);
        }

        private void Plug(string path, string vendor = "1908")
        {
            var dir = Path.Combine(UsbDevices, path);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "idVendor"), vendor + "\n");
            File.WriteAllText(Path.Combine(dir, "idProduct"), "0102\n");
        }

        private static async Task<string> Detail(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!;
        }

        public void Dispose()
        {
            foreach (var server in _servers) server.Dispose();
            if (Directory.Exists(_etc)) Directory.Delete(_etc, recursive: true);
        }

        [Fact]
        public async Task StatusListsTheDisplaysAndWhatIsConnected()
        {
            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            WriteDisplay("front", ThemeText("NAS", "usb:1-6"));
            Directory.CreateDirectory(Path.Combine(_etc, "displays", "removed"));
            Plug("1-5"); Plug("1-6"); Plug("1-7", vendor: "1d6b");

            using var client = Server();
            var status = await client.GetFromJsonAsync<JsonElement>("/api/status");

            Assert.Equal(new[] { "main usb:1-5", "front usb:1-6" }, status.GetProperty("displays").EnumerateArray()
                .Select(d => $"{d.GetProperty("name").GetString()} {d.GetProperty("port").GetString()}"));
            Assert.Equal(new[] { "usb:1-5", "usb:1-6" }, status.GetProperty("connected").EnumerateArray().Select(p => p.GetString()));
            Assert.False(status.GetProperty("canAdd").GetBoolean());
        }

        [Fact]
        public async Task EachDisplayHasItsOwnConfigAndTheme()
        {
            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            WriteDisplay("front", ThemeText("SimpleGreen", "usb:1-6"));
            using var client = Server();

            (await client.PostAsJsonAsync("/api/active/apply?display=front", new { theme = "SimpleRed" })).EnsureSuccessStatusCode();
            Assert.Equal(ThemeText("SimpleRed", "usb:1-6"), File.ReadAllText(ConfigOf("front")));
            Assert.Equal(ThemeText("SimpleBlue", "usb:1-5"), File.ReadAllText(MainConfig));

            var front = await client.GetFromJsonAsync<JsonElement>("/api/status?display=front");
            Assert.Equal("SimpleRed", front.GetProperty("active").GetProperty("theme").GetString());
            var main = await client.GetFromJsonAsync<JsonElement>("/api/status");
            Assert.Equal(JsonValueKind.Null, main.GetProperty("active").GetProperty("theme").ValueKind);

            var themes = await client.GetFromJsonAsync<JsonElement>("/api/themes?display=front");
            Assert.Equal("SimpleRed", themes.EnumerateArray().Single(t => t.GetProperty("active").GetBoolean()).GetProperty("name").GetString());

            Assert.Equal(ThemeText("SimpleRed", "usb:1-6"), await client.GetStringAsync("/api/active/source?display=front"));
            (await client.PutAsJsonAsync("/api/active/source?display=front", new { text = "# front\n", restart = false })).EnsureSuccessStatusCode();
            Assert.Equal("# front\n", File.ReadAllText(ConfigOf("front")));
            Assert.Equal(ThemeText("SimpleBlue", "usb:1-5"), await client.GetStringAsync("/api/active/source?display=main"));
        }

        [Theory]
        [InlineData("nope")]
        [InlineData("..")]
        [InlineData("../displays/front")]
        [InlineData("Front/")]
        public async Task AnUnknownDisplayIsNotFound(string name)
        {
            WriteMain(ThemeText("SimpleBlue"));
            WriteDisplay("front", ThemeText("SimpleGreen", "usb:1-6"));
            using var client = Server();
            foreach (var path in new[] { "/api/status", "/api/active/source", "/api/active/preview.png", "/api/daemon/log" })
            {
                using var response = await client.GetAsync($"{path}?display={Uri.EscapeDataString(name)}");
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }

        [Fact]
        public async Task TwoMirrorsGetTheirOwnPort()
        {
            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            WriteDisplay("front", ThemeText("NAS", "usb:1-6"));
            using var client = Server();

            (await client.PostAsJsonAsync("/api/active/apply", new { theme = "NAS" })).EnsureSuccessStatusCode();
            Assert.Equal(5901, DisplaySettings.Read(Theme.Load(MainConfig)).VncPort);
        }

        [Fact]
        public async Task ApplyingToAnAddedDisplayWithoutAPortIsRefused()
        {
            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            WriteDisplay("front", ThemeText("SimpleGreen"));
            using var client = Server();

            Assert.Contains("USB port", await Detail(await client.PostAsJsonAsync("/api/active/apply?display=front", new { theme = "SimpleRed" })));
            Assert.Equal(ThemeText("SimpleGreen"), File.ReadAllText(ConfigOf("front")));
        }

        [Fact]
        public async Task EachDisplayHasItsOwnRestartCommandAndLog()
        {
            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            WriteDisplay("front", ThemeText("SimpleGreen", "usb:1-6"));
            using var client = Server("Command", true, ("RestartCommand", "echo first"), ("DisplayRestartCommand", "echo unit@{display}"));

            (await client.PostAsync("/api/daemon/restart?display=front", null)).EnsureSuccessStatusCode();
            Assert.Contains(await client.GetFromJsonAsync<string[]>("/api/daemon/log?display=front") ?? [], l => l.EndsWith(" unit@front"));
            Assert.Empty(await client.GetFromJsonAsync<string[]>("/api/daemon/log") ?? []);

            (await client.PostAsync("/api/daemon/restart", null)).EnsureSuccessStatusCode();
            Assert.Contains(await client.GetFromJsonAsync<string[]>("/api/daemon/log") ?? [], l => l.EndsWith(" first"));
        }

        [Fact]
        public void TheDefaultRestartCommandUsesThePackagedServices()
        {
            var options = new EditorOptions();
            Assert.Equal("systemctl restart lcd4linux-ax206", options.RestartCommand);
            Assert.Equal("systemctl restart lcd4linux-ax206@{display}", options.DisplayRestartCommand);
        }

        // Adding displays from the page, where this server runs lcd4linux itself.

        [Fact]
        public async Task AddingADisplayTiesTheFirstOneToItsPort()
        {
            WriteMain("# mine\n" + ThemeText("SimpleBlue"));
            using var client = Server("Child");
            Assert.True((await client.GetFromJsonAsync<JsonElement>("/api/status")).GetProperty("canAdd").GetBoolean());

            var refused = await client.PostAsJsonAsync("/api/displays", new { name = "front", port = "usb:1-6", theme = "SimpleRed" });
            Assert.Contains("first display", await Detail(refused));
            Assert.False(File.Exists(ConfigOf("front")));

            var added = await client.PostAsJsonAsync("/api/displays", new { name = "front", port = "usb:1-6", theme = "SimpleRed", mainPort = "usb:1-5" });
            added.EnsureSuccessStatusCode();
            Assert.Equal("# mine\n" + ThemeText("SimpleBlue", "usb:1-5"), File.ReadAllText(MainConfig));
            Assert.Equal("# mine\n" + ThemeText("SimpleBlue"), File.ReadAllText(Directory.GetFiles(_etc, "*.bak.*").Single()));
            Assert.Equal(ThemeText("SimpleRed", "usb:1-6"), File.ReadAllText(ConfigOf("front")));
            Assert.Equal("SimpleRed\n", File.ReadAllText(Path.Combine(_etc, "displays", "front", ".current-theme")));
        }

        [Theory]
        [InlineData("front", "usb:1-7", "already a display")]
        [InlineData("main", "usb:1-7", "not a valid name")]
        [InlineData("a b", "usb:1-7", "not a valid name")]
        [InlineData("../x", "usb:1-7", "not a valid name")]
        [InlineData("-x", "usb:1-7", "not a valid name")]
        [InlineData("back\n", "usb:1-7", "not a valid name")]
        [InlineData("back", "usb0", "not a USB port")]
        [InlineData("back", "usb:1-7'", "not a USB port")]
        [InlineData("back", "usb:1-5", "already used by the main display")]
        [InlineData("back", "usb:1-6", "already used by the front display")]
        public async Task ABadDisplayIsRefused(string name, string port, string reason)
        {
            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            WriteDisplay("front", ThemeText("SimpleGreen", "usb:1-6"));
            using var client = Server("Child");

            Assert.Contains(reason, await Detail(await client.PostAsJsonAsync("/api/displays", new { name, port, theme = "SimpleRed" })));
            Assert.Equal(ThemeText("SimpleBlue", "usb:1-5"), File.ReadAllText(MainConfig));
            Assert.Equal(new[] { "front" }, Directory.GetDirectories(Path.Combine(_etc, "displays")).Select(Path.GetFileName));
        }

        [Fact]
        public async Task ARemovedDisplayKeepsABackup()
        {
            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            WriteDisplay("front", ThemeText("SimpleGreen", "usb:1-6"));
            using var client = Server("Child");

            Assert.Contains("can't be removed", await Detail(await client.DeleteAsync("/api/displays/main")));
            (await client.DeleteAsync("/api/displays/front")).EnsureSuccessStatusCode();
            Assert.False(File.Exists(ConfigOf("front")));
            Assert.Equal(ThemeText("SimpleGreen", "usb:1-6"), File.ReadAllText(Directory.GetFiles(Path.GetDirectoryName(ConfigOf("front"))!, "*.bak.*").Single()));
            Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync("/api/displays/front")).StatusCode);
        }

        [Fact]
        public async Task OnAHostDisplaysAreAddedWithTheCommandLineTool()
        {
            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            WriteDisplay("front", ThemeText("SimpleGreen", "usb:1-6"));
            using var client = Server("Command");

            Assert.Contains("lcd4linux-theme add", await Detail(await client.PostAsJsonAsync("/api/displays", new { name = "back", port = "usb:1-7", theme = "SimpleRed" })));
            Assert.Contains("lcd4linux-theme remove", await Detail(await client.DeleteAsync("/api/displays/front")));
            Assert.True(File.Exists(ConfigOf("front")));
        }

        [Fact]
        public async Task ChangingDisplaysNeedsThePassword()
        {
            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            WriteDisplay("front", ThemeText("SimpleGreen", "usb:1-6"));
            using var client = Server("Child", signedIn: false);

            Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync("/api/displays/front")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/displays", new { name = "back", port = "usb:1-7", theme = "SimpleRed" })).StatusCode);
        }

        [Fact]
        public async Task TurningADisplayChangesOnlyItsOrientation()
        {
            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            WriteDisplay("front", ThemeText("SimpleGreen", "usb:1-6"));
            using var client = Server("Command", settings: ("DisplayRestartCommand", "echo restarted {display}"));
            (await client.PostAsJsonAsync("/api/active/apply?display=front", new { theme = "SimpleRed" })).EnsureSuccessStatusCode();
            var before = File.ReadAllText(ConfigOf("front"));

            using var response = await client.PutAsJsonAsync("/api/active/orientation?display=front", new { orientation = 3 });
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(result.GetProperty("restart").GetProperty("ok").GetBoolean());
            Assert.Equal(before, File.ReadAllText(result.GetProperty("backup").GetString()!));

            Assert.Equal(before.Replace("\n    Orientation 1", "\n    Orientation 3"), File.ReadAllText(ConfigOf("front")));
            Assert.NotEqual(before, File.ReadAllText(ConfigOf("front")));
            Assert.Equal(ThemeText("SimpleBlue", "usb:1-5"), File.ReadAllText(MainConfig));

            var active = (await client.GetFromJsonAsync<JsonElement>("/api/status?display=front")).GetProperty("active");
            Assert.Equal("SimpleRed", active.GetProperty("theme").GetString());
            Assert.False(active.GetProperty("modified").GetBoolean());
        }

        [Fact]
        public async Task TurningAnEditedThemeLeavesItMarkedAsEdited()
        {
            using var client = Server();
            (await client.PostAsJsonAsync("/api/active/apply", new { theme = "SimpleRed" })).EnsureSuccessStatusCode();
            File.SetLastWriteTimeUtc(Path.Combine(_etc, ".current-theme"), DateTime.UtcNow.AddHours(-1));

            (await client.PutAsJsonAsync("/api/active/orientation", new { orientation = 3 })).EnsureSuccessStatusCode();
            var active = (await client.GetFromJsonAsync<JsonElement>("/api/status")).GetProperty("active");
            Assert.True(active.GetProperty("modified").GetBoolean());
        }

        [Fact]
        public async Task ChoosingTheSameOrientationKeepsTheConfigAsItIs()
        {
            WriteMain(ThemeText("SimpleBlue"));
            using var client = Server();
            using var response = await client.PutAsJsonAsync("/api/active/orientation", new { orientation = 1 });
            response.EnsureSuccessStatusCode();
            Assert.Equal(ThemeText("SimpleBlue"), File.ReadAllText(MainConfig));
            Assert.Empty(Directory.GetFiles(_etc, "*.bak.*"));
        }

        [Fact]
        public async Task AConfigWithoutAnOrientationIsLandscape()
        {
            WriteMain("Display dpf {\n    Driver 'DPF'\n    Port 'usb0'\n}\nDisplay 'dpf'\n");
            using var client = Server();
            Assert.Equal(0, (await Orientation(client)).GetInt32());
            (await client.PutAsJsonAsync("/api/active/orientation", new { orientation = 2 })).EnsureSuccessStatusCode();
            Assert.Equal(2, (await Orientation(client)).GetInt32());
        }

        [Theory]
        [InlineData("Driver 'DPF'\n    Orientation 3", 3)]
        [InlineData("Driver 'DPF'\n    Orientation '1'", 1)]
        [InlineData("Driver 'DPF'\n    Orientation 1+2", null)]
        [InlineData("Driver 'DPF'\n    Orientation 7", null)]
        [InlineData("Driver 'VNC'\n    Orientation 1", null)]
        public async Task StatusTellsTheOrientationThatCanBeChanged(string display, int? expected)
        {
            WriteMain($"Display d {{\n    {display}\n}}\nDisplay 'd'\n");
            using var client = Server();
            var orientation = await Orientation(client);
            Assert.Equal(expected, orientation.ValueKind == JsonValueKind.Null ? null : orientation.GetInt32());
        }

        [Theory]
        [InlineData("Driver 'DPF'\n    Orientation 1", 0, "portrait")]
        [InlineData("Driver 'DPF'\n    Orientation 0", 3, "landscape")]
        [InlineData("Driver 'DPF'\n    Orientation 1", 5, "0 to 3")]
        [InlineData("Driver 'DPF'\n    Orientation 1", -1, "0 to 3")]
        [InlineData("Driver 'DPF'\n    Orientation 1+2", 1, "text")]
        [InlineData("Driver 'VNC'", 2, "AX206")]
        public async Task AnOrientationThatDoesNotFitIsRefused(string display, int orientation, string reason)
        {
            var config = $"Display d {{\n    {display}\n}}\nDisplay 'd'\n";
            WriteMain(config);
            using var client = Server();
            using var response = await client.PutAsJsonAsync("/api/active/orientation", new { orientation });
            Assert.Contains(reason, await Detail(response));
            Assert.Equal(config, File.ReadAllText(MainConfig));
        }

        [Fact]
        public async Task WithoutAConfigThereIsNoOrientation()
        {
            using var client = Server();
            Assert.Equal(JsonValueKind.Null, (await Orientation(client)).ValueKind);
            using var response = await client.PutAsJsonAsync("/api/active/orientation", new { orientation = 1 });
            Assert.Contains("theme", await Detail(response));
            Assert.False(File.Exists(MainConfig));
        }

        [Fact]
        public async Task TurningADisplayNeedsThePassword()
        {
            WriteMain(ThemeText("SimpleBlue"));
            using var client = Server(signedIn: false);
            using var response = await client.PutAsJsonAsync("/api/active/orientation", new { orientation = 3 });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(ThemeText("SimpleBlue"), File.ReadAllText(MainConfig));
        }

        [Fact]
        public async Task DimmingADisplayChangesOnlyItsBacklight()
        {
            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            WriteDisplay("front", ThemeText("SimpleGreen", "usb:1-6"));
            using var client = Server("Command", settings: ("DisplayRestartCommand", "echo restarted {display}"));
            (await client.PostAsJsonAsync("/api/active/apply?display=front", new { theme = "SimpleRed" })).EnsureSuccessStatusCode();
            var before = File.ReadAllText(ConfigOf("front"));

            using var response = await client.PutAsJsonAsync("/api/active/backlight?display=front", new { backlight = 2 });
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(result.GetProperty("restart").GetProperty("ok").GetBoolean());
            Assert.Equal(before, File.ReadAllText(result.GetProperty("backup").GetString()!));

            Assert.Equal(before.Replace("\n    backlight 7", "\n    backlight 2"), File.ReadAllText(ConfigOf("front")));
            Assert.NotEqual(before, File.ReadAllText(ConfigOf("front")));
            Assert.Equal(ThemeText("SimpleBlue", "usb:1-5"), File.ReadAllText(MainConfig));

            var status = await client.GetFromJsonAsync<JsonElement>("/api/status?display=front");
            Assert.Equal(2, status.GetProperty("backlight").GetInt32());
            Assert.Equal("SimpleRed", status.GetProperty("active").GetProperty("theme").GetString());
            Assert.False(status.GetProperty("active").GetProperty("modified").GetBoolean());
        }

        [Fact]
        public async Task TheBacklightOutlivesTheTheme()
        {
            WriteMain(ThemeText("SimpleBlue"));
            using var client = Server();
            (await client.PutAsJsonAsync("/api/active/backlight", new { backlight = 0 })).EnsureSuccessStatusCode();
            (await client.PostAsJsonAsync("/api/active/apply", new { theme = "Cyberdeck" })).EnsureSuccessStatusCode();
            Assert.Equal(0, (await Status(client, "backlight")).GetInt32());
        }

        [Theory]
        [InlineData("Driver 'DPF'", "", 7)]
        [InlineData("Driver 'DPF'\n    Backlight 0", "", 0)]
        [InlineData("Driver 'DPF'\n    Backlight '4'", "", 4)]
        [InlineData("Driver 'DPF'\n    Backlight light", "light 5", 5)]
        [InlineData("Driver 'DPF'\n    Backlight light", "light 2+3", null)]
        [InlineData("Driver 'DPF'\n    Backlight light", "other 5", null)]
        [InlineData("Driver 'DPF'\n    Backlight 2+3", "", null)]
        [InlineData("Driver 'DPF'\n    Backlight 8", "", null)]
        [InlineData("Driver 'VNC'\n    Backlight 3", "", null)]
        public async Task StatusTellsTheBacklightThatCanBeChanged(string display, string variables, int? expected)
        {
            WriteMain($"Display d {{\n    {display}\n}}\nVariables {{\n    {variables}\n}}\nDisplay 'd'\n");
            using var client = Server();
            var backlight = await Status(client, "backlight");
            Assert.Equal(expected, backlight.ValueKind == JsonValueKind.Null ? null : backlight.GetInt32());
        }

        [Theory]
        [InlineData("Driver 'DPF'", 8, "0 to 7")]
        [InlineData("Driver 'DPF'", -1, "0 to 7")]
        [InlineData("Driver 'DPF'", null, "0 to 7")]
        [InlineData("Driver 'DPF'\n    Backlight 2+3", 1, "text")]
        [InlineData("Driver 'VNC'", 2, "AX206")]
        public async Task ABacklightThatCannotBeSetIsRefused(string display, int? backlight, string reason)
        {
            var config = $"Display d {{\n    {display}\n}}\nDisplay 'd'\n";
            WriteMain(config);
            using var client = Server();
            using var response = await client.PutAsJsonAsync("/api/active/backlight", new { backlight });
            Assert.Contains(reason, await Detail(response));
            Assert.Equal(config, File.ReadAllText(MainConfig));
        }

        [Fact]
        public async Task WithoutAConfigThereIsNoBacklight()
        {
            using var client = Server();
            Assert.Equal(JsonValueKind.Null, (await Status(client, "backlight")).ValueKind);
            using var response = await client.PutAsJsonAsync("/api/active/backlight", new { backlight = 1 });
            Assert.Contains("theme", await Detail(response));
            Assert.False(File.Exists(MainConfig));
        }

        [Fact]
        public async Task DimmingADisplayNeedsThePassword()
        {
            WriteMain(ThemeText("SimpleBlue"));
            using var client = Server(signedIn: false);
            using var response = await client.PutAsJsonAsync("/api/active/backlight", new { backlight = 3 });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(ThemeText("SimpleBlue"), File.ReadAllText(MainConfig));
        }

        private static Task<JsonElement> Orientation(HttpClient client) => Status(client, "orientation");

        private static async Task<JsonElement> Status(HttpClient client, string setting) =>
            (await client.GetFromJsonAsync<JsonElement>("/api/status")).GetProperty(setting);

        [DllImport("libc", EntryPoint = "umask")]
        private static extern uint SetUmask(uint mask);

        /// <summary>lcd4linux runs the commands in a config as root, so nobody else may write next to it.</summary>
        [Fact]
        public async Task OnlyTheOwnerCanWriteToADisplayWithoutAUmask()
        {
            if (OperatingSystem.IsWindows()) return; // no permission bits

            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            using var client = Server("Child");
            var umask = SetUmask(0);
            try
            {
                (await client.PostAsJsonAsync("/api/displays", new { name = "front", port = "usb:1-6", theme = "SimpleRed" })).EnsureSuccessStatusCode();
            }
            finally
            {
                SetUmask(umask);
            }

            const UnixFileMode privateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            const UnixFileMode readableFile = privateFile | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
            const UnixFileMode folder = readableFile | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            var front = Path.GetDirectoryName(ConfigOf("front"))!;
            Assert.Equal(folder, File.GetUnixFileMode(Path.GetDirectoryName(front)!));
            Assert.Equal(folder, File.GetUnixFileMode(front));
            Assert.Equal(readableFile, File.GetUnixFileMode(Path.Combine(front, ".current-theme")));
            Assert.Equal(privateFile, File.GetUnixFileMode(ConfigOf("front")));
        }

        [Fact]
        public async Task RunsOneProcessPerDisplay()
        {
            if (OperatingSystem.IsWindows()) return; // the stand-in for lcd4linux is a shell script

            WriteMain(ThemeText("SimpleBlue", "usb:1-5"));
            var script = Path.Combine(_etc, "fake-lcd4linux");
            File.WriteAllText(script, "#!/bin/sh\necho \"config $3 display '$LCD4LINUX_DISPLAY'\"\nexec sleep 60\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var client = Server("Child", true, ("Lcd4LinuxPath", script), ("DataDir", ConfigDocumentTests.RepoRoot));

            await WaitForLog(client, "main", $"config {MainConfig} display ''");
            var mainBefore = await RunningMessage(client, "main");

            (await client.PostAsJsonAsync("/api/displays", new { name = "front", port = "usb:1-6", theme = "SimpleRed" })).EnsureSuccessStatusCode();
            await WaitForLog(client, "front", $"config {ConfigOf("front")} display 'front'");
            Assert.Equal(mainBefore, await RunningMessage(client, "main"));

            var pid = int.Parse((await RunningMessage(client, "front"))!.Split("pid ")[1].TrimEnd(')'));
            (await client.DeleteAsync("/api/displays/front")).EnsureSuccessStatusCode();
            Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(pid));
            Assert.Equal(mainBefore, await RunningMessage(client, "main"));

            (await client.PostAsJsonAsync("/api/displays", new { name = "front", port = "usb:1-6", theme = "SimpleRed" })).EnsureSuccessStatusCode();
            await WaitForLog(client, "front", "display 'front'");
        }

        private static async Task<string?> RunningMessage(HttpClient client, string display)
        {
            var daemon = (await client.GetFromJsonAsync<JsonElement>($"/api/status?display={display}")).GetProperty("daemon");
            Assert.True(daemon.GetProperty("running").GetBoolean());
            return daemon.GetProperty("message").GetString();
        }

        private static async Task WaitForLog(HttpClient client, string display, string text)
        {
            string[] log = [];
            for (int i = 0; i < 100; i++)
            {
                log = await client.GetFromJsonAsync<string[]>($"/api/daemon/log?display={display}") ?? [];
                if (log.Any(l => l.Contains(text))) return;
                await Task.Delay(50);
            }
            Assert.Fail($"'{text}' is not in the log:\n{string.Join('\n', log)}");
        }
    }

    public class PhysicalPortTests
    {
        [Theory]
        [InlineData("usb:1-5", true)]
        [InlineData("usb:255-255", true)]
        [InlineData("usb:1-1.2.3.4.5.6.7", true)]
        [InlineData("usb:1-1.2.3.4.5.6.7.8", false)]
        [InlineData("usb:1-256", false)]
        [InlineData("usb:1-99999999999", false)]
        [InlineData("usb:0-1", false)]
        [InlineData("usb:1-05", false)]
        [InlineData("usb:1", false)]
        [InlineData("usb:1.5", false)]
        [InlineData("usb:1-5.", false)]
        [InlineData("usb:1-5\n", false)]
        [InlineData("usb:1-\u0665", false)]
        [InlineData("usb0", false)]
        [InlineData("", false)]
        public void OnlyWhatTheDriverAccepts(string port, bool valid) =>
            Assert.Equal(valid, DisplaySettings.IsPhysicalPort(port));
    }
}
