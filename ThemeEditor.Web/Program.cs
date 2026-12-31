using System.Reflection;
using Microsoft.AspNetCore.Http.HttpResults;
using ThemeEditor.Mcp;
using ThemeEditor.Models;
using ThemeEditor.Web;

var builder = WebApplication.CreateBuilder(args);

var options = builder.Configuration.GetSection(EditorOptions.Section).Get<EditorOptions>() ?? new EditorOptions();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ThemeCatalog>();
builder.Services.AddSingleton<DisplayCatalog>();
builder.Services.AddSingleton<ActiveConfig>();
switch (options.Daemon)
{
    case DaemonMode.Child:
        builder.Services.AddSingleton<ChildDaemon>();
        builder.Services.AddSingleton<IDaemonControl>(sp => sp.GetRequiredService<ChildDaemon>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ChildDaemon>());
        break;
    case DaemonMode.Command:
        builder.Services.AddSingleton<IDaemonControl, CommandDaemon>();
        break;
    default:
        builder.Services.AddSingleton<IDaemonControl, UnmanagedDaemon>();
        break;
}

if (options.Mcp) McpEndpoint.AddServices(builder.Services, new ThemeFolders(options.DataDir, options.PicturesDir));

var app = builder.Build();

app.Logger.LogInformation("Themes from {ThemesDir}, live config {ConfigFile}, daemon mode {Mode}",
    options.ThemesDir, options.ConfigFile, options.Daemon);
if (!options.EditingEnabled)
    app.Logger.LogWarning("No password is set (ThemeEditor__Password), so the server is read-only");
if (options.Mcp)
    app.Logger.LogInformation("MCP clients can make themes at {Path}, with the password", McpEndpoint.Path);

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.XContentTypeOptions = "nosniff";
    headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; frame-ancestors 'self'";
    headers["Referrer-Policy"] = "no-referrer";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();

// Every /api route can take ?display=name for an added display; without it, it is about the first one.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") &&
        context.RequestServices.GetRequiredService<DisplayCatalog>().For(context) == null)
    {
        await Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such display",
            detail: "There is no display with that name.").ExecuteAsync(context);
        return;
    }
    await next();
});

var version = typeof(EditorOptions).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
var api = app.MapGroup("/api");

// Read-only: browsing and previewing the installed themes.

api.MapGet("/status", (Selected selected, DisplayCatalog displays, ActiveConfig active, IDaemonControl daemon) => new
{
    version,
    editing = options.EditingEnabled,
    mcp = options.Mcp,
    display = selected.Display.Name,
    active = active.Status(selected.Display),
    orientation = active.Orientation(selected.Display),
    backlight = active.Backlight(selected.Display),
    daemon = daemon.State(selected.Display),
    displays = displays.List().Select(d => new { d.Name, Port = active.Port(d) }),
    connected = displays.ConnectedPorts(),
    canAdd = daemon.HowToChangeDisplays == null,
});

api.MapGet("/themes", (Selected selected, ThemeCatalog catalog, ActiveConfig active) =>
{
    var current = active.Status(selected.Display).Theme;
    return catalog.List().Select(t => new { t.Name, t.File, Active = t.Name == current });
});

api.MapGet("/themes/{name}/preview.png", Results<FileContentHttpResult, NotFound> (string name, double? level, ThemeCatalog catalog, HttpContext context) =>
{
    var theme = catalog.Find(name);
    if (theme == null) return TypedResults.NotFound();
    context.Response.Headers.CacheControl = "private, max-age=60";
    return TypedResults.File(Preview.RenderPng(catalog.Load(theme), level ?? Preview.DefaultLevel, DateTime.Now), "image/png");
});

api.MapGet("/themes/{name}/source", Results<ContentHttpResult, NotFound> (string name, ThemeCatalog catalog) =>
{
    var theme = catalog.Find(name);
    return theme == null
        ? TypedResults.NotFound()
        : TypedResults.Text(catalog.Load(theme).Document.ToText(), "text/plain; charset=utf-8");
});

api.MapGet("/active/preview.png", Results<FileContentHttpResult, NotFound> (double? level, Selected selected, ActiveConfig active, HttpContext context) =>
{
    var theme = active.Load(selected.Display);
    if (theme == null) return TypedResults.NotFound();
    context.Response.Headers.CacheControl = "no-store";
    return TypedResults.File(Preview.RenderPng(theme, level ?? Preview.DefaultLevel, DateTime.Now), "image/png");
});

// Editing: needs the password. The live config can hold credentials (MQTT,
// mail), so reading it needs the password too.

var edit = api.MapGroup("")
    .AddEndpointFilter((context, next) => EditorAuth.Check(context.HttpContext, options) is { } denied
        ? ValueTask.FromResult<object?>(denied)
        : next(context));

edit.MapPost("/auth", () => TypedResults.NoContent());

edit.MapPost("/active/apply", async Task<Results<Ok<ApplyResult>, NotFound<string>, ProblemHttpResult>> (
    ApplyRequest request, Selected selected, ThemeCatalog catalog, ActiveConfig active, IDaemonControl daemon, CancellationToken ct) =>
{
    var theme = catalog.Find(request.Theme);
    if (theme == null) return TypedResults.NotFound($"No theme named '{request.Theme}'.");

    try
    {
        var backup = await active.ApplyAsync(selected.Display, theme, ct);
        var restart = await daemon.RestartAsync(selected.Display, ct);
        return TypedResults.Ok(new ApplyResult(theme.Name, backup, restart));
    }
    catch (DisplayException ex)
    {
        return TypedResults.Problem(statusCode: 400, title: "Can't apply the theme", detail: ex.Message);
    }
});

edit.MapPut("/active/orientation", async Task<Results<Ok<SettingResult>, ProblemHttpResult>> (
    OrientationRequest request, Selected selected, ActiveConfig active, IDaemonControl daemon, CancellationToken ct) =>
{
    try
    {
        var backup = await active.SetOrientationAsync(selected.Display, request.Orientation, ct);
        return TypedResults.Ok(new SettingResult(backup, await daemon.RestartAsync(selected.Display, ct)));
    }
    catch (DisplayException ex)
    {
        return TypedResults.Problem(statusCode: 400, title: "Can't change the orientation", detail: ex.Message);
    }
});

edit.MapPut("/active/backlight", async Task<Results<Ok<SettingResult>, ProblemHttpResult>> (
    BacklightRequest request, Selected selected, ActiveConfig active, IDaemonControl daemon, CancellationToken ct) =>
{
    try
    {
        var backup = await active.SetBacklightAsync(selected.Display, request.Backlight, ct);
        return TypedResults.Ok(new SettingResult(backup, await daemon.RestartAsync(selected.Display, ct)));
    }
    catch (DisplayException ex)
    {
        return TypedResults.Problem(statusCode: 400, title: "Can't change the backlight", detail: ex.Message);
    }
});

edit.MapPost("/displays", async Task<Results<Ok<RestartResult>, NotFound<string>, ProblemHttpResult>> (
    AddDisplayRequest request, DisplayCatalog displays, ThemeCatalog catalog, ActiveConfig active, IDaemonControl daemon, CancellationToken ct) =>
{
    const string title = "Can't add the display";
    if (daemon.HowToChangeDisplays is { } instead) return TypedResults.Problem(statusCode: 400, title: title, detail: instead);
    var theme = catalog.Find(request.Theme);
    if (theme == null) return TypedResults.NotFound($"No theme named '{request.Theme}'.");

    try
    {
        bool mainChanged = await active.AddAsync(request.Name, request.Port, theme, request.MainPort, ct);
        // The first display lets go of the new one before that one starts.
        if (mainChanged) await daemon.RestartAsync(displays.Main, ct);
        return TypedResults.Ok(await daemon.RestartAsync(displays.Find(request.Name)!, ct));
    }
    catch (DisplayException ex)
    {
        return TypedResults.Problem(statusCode: 400, title: title, detail: ex.Message);
    }
});

edit.MapDelete("/displays/{name}", async Task<Results<Ok<RemoveDisplayResult>, NotFound, ProblemHttpResult>> (
    string name, DisplayCatalog displays, ActiveConfig active, IDaemonControl daemon, CancellationToken ct) =>
{
    const string title = "Can't remove the display";
    var display = displays.Find(name);
    if (display == null) return TypedResults.NotFound();
    if (display.IsMain) return TypedResults.Problem(statusCode: 400, title: title, detail: "The first display can't be removed.");
    if (daemon.HowToChangeDisplays is { } instead) return TypedResults.Problem(statusCode: 400, title: title, detail: instead);

    await daemon.StopAsync(display, ct);
    return TypedResults.Ok(new RemoveDisplayResult(await active.RemoveAsync(display, ct)));
});

edit.MapGet("/active/source", Results<ContentHttpResult, NotFound> (Selected selected, ActiveConfig active) =>
{
    var text = active.ReadSource(selected.Display);
    return text == null ? TypedResults.NotFound() : TypedResults.Text(text, "text/plain; charset=utf-8");
});

edit.MapPut("/active/source", async Task<Results<Ok<SaveResult>, ProblemHttpResult>> (
    SaveRequest request, Selected selected, ActiveConfig active, IDaemonControl daemon, CancellationToken ct) =>
{
    try
    {
        await active.SaveSourceAsync(selected.Display, request.Text, ct);
    }
    catch (System.Text.EncoderFallbackException ex)
    {
        return TypedResults.Problem(statusCode: 400, title: "The config can't hold that text",
            detail: $"The config is saved as Latin-1, which has no character for '{ex.CharUnknown}'.");
    }
    var restart = request.Restart ? await daemon.RestartAsync(selected.Display, ct) : null;
    return TypedResults.Ok(new SaveResult(restart));
});

// The browser editor: apply steps to config text and render the result. Nothing is written until the
// browser saves through PUT /active/source.
edit.MapPost("/editor/edit", Results<Ok<EditResponse>, ProblemHttpResult> (EditRequest request) =>
{
    try
    {
        return TypedResults.Ok(EditorApi.Edit(request, options.DataDir, DateTime.Now));
    }
    catch (Exception ex) when (ex is EditException or InvalidOperationException or ArgumentException)
    {
        return TypedResults.Problem(statusCode: 400, title: "Can't make that change", detail: ex.Message);
    }
});

edit.MapGet("/editor/files", () => EditorApi.Files(options.DataDir));

edit.MapPost("/daemon/restart", (Selected selected, IDaemonControl daemon, CancellationToken ct) => daemon.RestartAsync(selected.Display, ct));

edit.MapGet("/daemon/log", (Selected selected, IDaemonControl daemon) => daemon.RecentOutput(selected.Display));

if (options.Mcp) McpEndpoint.Map(app, context => EditorAuth.Check(context, options, allowBearer: true));

app.Run();

/// <summary>The display a request is about. A name that doesn't exist was answered before this.</summary>
internal sealed record Selected(LcdDisplay Display)
{
    public static ValueTask<Selected?> BindAsync(HttpContext context) =>
        ValueTask.FromResult(context.RequestServices.GetRequiredService<DisplayCatalog>().For(context) is { } display ? new Selected(display) : null);
}

/// <param name="MainPort">The port of the first display, needed when its config doesn't have one yet.</param>
internal sealed record AddDisplayRequest(string Name, string Port, string Theme, string? MainPort);

internal sealed record RemoveDisplayResult(string Backup);

internal sealed record ApplyRequest(string Theme);

internal sealed record ApplyResult(string Theme, string? Backup, RestartResult Restart);

internal sealed record OrientationRequest(int? Orientation);

internal sealed record BacklightRequest(int? Backlight);

internal sealed record SettingResult(string? Backup, RestartResult Restart);

internal sealed record SaveRequest(string Text, bool Restart);

internal sealed record SaveResult(RestartResult? Restart);
