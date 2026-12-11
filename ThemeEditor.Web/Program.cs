using System.Reflection;
using Microsoft.AspNetCore.Http.HttpResults;
using ThemeEditor.Web;

var builder = WebApplication.CreateBuilder(args);

var options = builder.Configuration.GetSection(EditorOptions.Section).Get<EditorOptions>() ?? new EditorOptions();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ThemeCatalog>();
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

var app = builder.Build();

app.Logger.LogInformation("Themes from {ThemesDir}, live config {ConfigFile}, daemon mode {Mode}",
    options.ThemesDir, options.ConfigFile, options.Daemon);
if (!options.EditingEnabled)
    app.Logger.LogWarning("No password is set (ThemeEditor__Password), so the server is read-only");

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

var version = typeof(EditorOptions).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
var api = app.MapGroup("/api");

// Read-only: browsing and previewing the installed themes.

api.MapGet("/status", (ActiveConfig active, IDaemonControl daemon) => new
{
    version,
    editing = options.EditingEnabled,
    active = active.Status(),
    daemon = daemon.State,
});

api.MapGet("/themes", (ThemeCatalog catalog, ActiveConfig active) =>
{
    var current = active.Status().Theme;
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

api.MapGet("/active/preview.png", Results<FileContentHttpResult, NotFound> (double? level, ActiveConfig active, HttpContext context) =>
{
    var theme = active.Load();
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

edit.MapPost("/active/apply", async Task<Results<Ok<ApplyResult>, NotFound<string>>> (
    ApplyRequest request, ThemeCatalog catalog, ActiveConfig active, IDaemonControl daemon, CancellationToken ct) =>
{
    var theme = catalog.Find(request.Theme);
    if (theme == null) return TypedResults.NotFound($"No theme named '{request.Theme}'.");

    var backup = await active.ApplyAsync(theme, ct);
    var restart = await daemon.RestartAsync(ct);
    return TypedResults.Ok(new ApplyResult(theme.Name, backup, restart));
});

edit.MapGet("/active/source", Results<ContentHttpResult, NotFound> (ActiveConfig active) =>
{
    var text = active.ReadSource();
    return text == null ? TypedResults.NotFound() : TypedResults.Text(text, "text/plain; charset=utf-8");
});

edit.MapPut("/active/source", async Task<Results<Ok<SaveResult>, ProblemHttpResult>> (
    SaveRequest request, ActiveConfig active, IDaemonControl daemon, CancellationToken ct) =>
{
    try
    {
        await active.SaveSourceAsync(request.Text, ct);
    }
    catch (System.Text.EncoderFallbackException ex)
    {
        return TypedResults.Problem(statusCode: 400, title: "The config can't hold that text",
            detail: $"The config is saved as Latin-1, which has no character for '{ex.CharUnknown}'.");
    }
    var restart = request.Restart ? await daemon.RestartAsync(ct) : null;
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

edit.MapPost("/daemon/restart", (IDaemonControl daemon, CancellationToken ct) => daemon.RestartAsync(ct));

edit.MapGet("/daemon/log", (IDaemonControl daemon) => daemon.RecentOutput);

app.Run();

internal sealed record ApplyRequest(string Theme);

internal sealed record ApplyResult(string Theme, string? Backup, RestartResult Restart);

internal sealed record SaveRequest(string Text, bool Restart);

internal sealed record SaveResult(RestartResult? Restart);
