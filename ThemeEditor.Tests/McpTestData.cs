using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using SkiaSharp;
using ThemeEditor.Mcp;

namespace ThemeEditor.Tests
{
    /// <summary>A throwaway data folder with one theme, one font and a folder of pictures to import, next to files nobody may reach.</summary>
    public sealed class McpTestData : IDisposable
    {
        public const string Font = "fonts/mono/Mono.ttf";
        public const string SampleConfig = "themes/Sample/dpf_sample.conf";

        /// <summary>
        /// Odd on purpose: Windows line endings, tabs, trailing blanks, comments and a Latin-1 degree sign,
        /// none of which may change unless the line is edited.
        /// </summary>
        public const string SampleText =
            "# Sample\r\nDisplay dpf {\r\n    Driver 'DPF'\r\n    Orientation 1\r\n}\r\nVariables {\r\n\ttick   1000   # every second\r\n}\r\n" +
            "Widget Background {\r\n    class 'Image'\r\n    file 'themes/Sample/Back.png'\r\n}\r\n" +
            "Widget Temp {\r\n    class  'Truetype'  \r\n    expression '42\u00b0C'\r\n    font 'fonts/mono/Mono.ttf'\r\n    size 12\r\n    fcolor 'ffffff'   # white\r\n    width 80\r\n    height 20\r\n    update tick\r\n}\r\n" +
            "Layout main {\r\n    Layer 1 {\r\n        X10.Y10   'Temp'\r\n    }\r\n    Layer 2 {\r\n        X1.Y1 'Background'\r\n    }\r\n}\r\n" +
            "Display 'dpf'\r\nLayout 'main'";

        public McpTestData()
        {
            Root = Directory.CreateTempSubdirectory("lcd4linux-mcp-").FullName;
            Write(SampleConfig, Encoding.Latin1.GetBytes(SampleText));
            Write("themes/Sample/Back.png", Png(320, 480, SKColors.DarkBlue));
            Write("themes/Sample/preview.png", Png(320, 480, SKColors.Black));
            Write("outside/secret.png", Png(100, 100, SKColors.Red));
            Write("outside/dpf_secret.conf", Encoding.UTF8.GetBytes("Display dpf {\n}\n"));
            Write("pictures/photo.png", Png(800, 400, SKColors.Lime));
            Directory.CreateDirectory(PathOf("fonts/mono"));
            File.Copy(Path.Combine(ConfigDocumentTests.RepoRoot, "fonts", "jetbrains-mono", "JetBrainsMono-Regular.ttf"), PathOf(Font));
        }

        public string Root { get; }

        /// <summary>The folder the server is given; "outside" and "pictures" are next to it.</summary>
        public string DataDir => Path.Combine(Root, "data");

        public string Pictures => Path.Combine(Root, "pictures");

        public ThemeFolders Folders(bool pictures = true) => new(DataDir, pictures ? Pictures : null);

        public ThemeStudio Studio() => new(Folders(), TimeProvider.System);

        public string PathOf(string configPath) => Path.Combine(DataDir, configPath);

        public byte[] Read(string configPath) => File.ReadAllBytes(PathOf(configPath));

        /// <summary>Links a folder. Windows needs no special rights for a junction, unlike a symbolic link.</summary>
        public void Link(string link, string target)
        {
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(link, target);
                return;
            }
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
            process.WaitForExit();
            if (process.ExitCode != 0) throw new IOException("Couldn't make a junction.");
        }

        public static byte[] Png(int width, int height, SKColor color)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(color);
            using var image = SKImage.FromBitmap(bitmap);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }

        public void Dispose()
        {
            // Links go first, so deleting the rest can't follow them.
            foreach (var dir in Directory.GetDirectories(Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                if (Directory.Exists(dir) && new DirectoryInfo(dir).LinkTarget != null) Directory.Delete(dir);
            Directory.Delete(Root, recursive: true);
        }

        private void Write(string path, byte[] bytes)
        {
            var full = path.StartsWith("themes/", StringComparison.Ordinal) ? PathOf(path) : Path.Combine(Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, bytes);
        }
    }
}
