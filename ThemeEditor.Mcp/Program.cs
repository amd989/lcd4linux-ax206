using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ThemeEditor.Mcp;

const string usage = """
    Usage: ThemeEditor.Mcp [--data-dir <folder>] [--pictures <folder>]

      --data-dir <folder>  The folder that holds themes/ and fonts/. Themes are read from and saved to it.
                           Default: the nearest one, starting at the current folder and going up.
      --pictures <folder>  A folder pictures may be imported from. Default: none.

    Speaks the Model Context Protocol on stdin and stdout. An MCP client starts it; it isn't meant to be run by hand.
    """;

string? dataDir = null, pictures = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] is "--help" or "-h")
    {
        Console.Error.WriteLine(usage);
        return 0;
    }
    if (args[i] is not ("--data-dir" or "--pictures")) return Fail($"Unknown option '{args[i]}'.");
    if (i + 1 == args.Length || args[i + 1].Length == 0) return Fail($"{args[i]} needs a folder.");
    if (args[i] == "--data-dir") dataDir = args[++i];
    else pictures = args[++i];
}

dataDir ??= FindDataDir(Environment.CurrentDirectory);
if (dataDir == null) return Fail("There is no themes folder here or in a folder above. Pass --data-dir.");
if (!Directory.Exists(Path.Combine(dataDir, "themes"))) return Fail($"There is no themes folder in '{dataDir}'.");
if (pictures != null && !Directory.Exists(pictures)) return Fail($"There is no folder '{pictures}'.");

// The options above are the only configuration, so the host doesn't get to see them or read any files.
var builder = Host.CreateEmptyApplicationBuilder(null);
// stdout belongs to the protocol.
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddThemeTools(new ThemeFolders(dataDir, pictures)).WithStdioServerTransport();
await builder.Build().RunAsync();
return 0;

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    Console.Error.WriteLine();
    Console.Error.WriteLine(usage);
    return 2;
}

static string? FindDataDir(string start)
{
    for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
        if (Directory.Exists(Path.Combine(dir.FullName, "themes")) && Directory.Exists(Path.Combine(dir.FullName, "fonts")))
            return dir.FullName;
    return null;
}
