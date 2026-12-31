using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ThemeEditor.Models
{
    /// <summary>What the editor remembers about its MCP server between runs.</summary>
    public sealed class McpSettings
    {
        public const int DefaultPort = 5290;

        public bool Enabled { get; set; }

        /// <summary>The folder that holds themes/ and fonts/.</summary>
        public string? DataDir { get; set; }

        public int Port { get; set; } = DefaultPort;

        /// <summary>
        /// What clients sign in with. It stays the same, so a client only has to be set up once. It keeps out
        /// web pages and other users of this computer, who can reach the port too.
        /// </summary>
        public string Token { get; set; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

        public static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "lcd4linux-theme-editor", "mcp.json");

        /// <summary>Reads the settings. A file that is missing or damaged gives new ones.</summary>
        public static McpSettings Load(string path)
        {
            try
            {
                var settings = JsonSerializer.Deserialize<McpSettings>(File.ReadAllText(path));
                if (settings is { Token.Length: >= 32, Port: >= 1024 and <= 65535 }) return settings;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
            }
            return new McpSettings();
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // A new file, so that the token is never in one that others can read.
            var temporary = path + ".new";
            File.Delete(temporary);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
                JsonSerializer.Serialize(stream, this, new JsonSerializerOptions { WriteIndented = true });
            File.Move(temporary, path, overwrite: true);
        }
    }
}
