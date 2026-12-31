using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ThemeEditor.Models
{
    /// <summary>A folder the user gave the sandboxed Mac app access to, kept as a security-scoped bookmark.</summary>
    public sealed class GrantedFolder
    {
        public string Path { get; set; } = string.Empty;
        public string Bookmark { get; set; } = string.Empty;
    }

    /// <summary>
    /// What the editor remembers between runs, as JSON in the user's application data folder
    /// (inside the app's container on the Mac App Store build).
    /// </summary>
    public sealed class EditorSettings
    {
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

        /// <summary>Where "New from sample" copied a theme last time.</summary>
        public string? SamplesFolder { get; set; }

        public List<GrantedFolder> GrantedFolders { get; set; } = new();

        public static string DefaultPath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "lcd4linux-theme-editor", "settings.json");

        /// <summary>Reads the settings; missing or unreadable settings give the defaults.</summary>
        public static EditorSettings Load(string path)
        {
            try
            {
                if (File.Exists(path))
                    return JsonSerializer.Deserialize<EditorSettings>(File.ReadAllText(path), Json) ?? new EditorSettings();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
            }
            return new EditorSettings();
        }

        /// <summary>Writes the settings. A failure only costs what they remember, so it is ignored.</summary>
        public void Save(string path)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
