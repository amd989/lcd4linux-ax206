using ThemeEditor.Mcp;

namespace ThemeEditor.Web;

/// <summary>
/// The theme tools for MCP clients on other machines. The tools write themes
/// but can't apply one, so nothing they save runs until the user picks it.
/// </summary>
public static class McpEndpoint
{
    public const string Path = "/mcp";

    public static void AddServices(IServiceCollection services, EditorOptions options) =>
        services.AddThemeTools(new ThemeFolders(options.DataDir, options.PicturesDir))
            // Each request stands alone. Unsaved themes are kept by ThemeStudio, not by a session.
            .WithHttpTransport(http => http.Stateless = true);

    public static void Map(WebApplication app, EditorOptions options)
    {
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(Path) && Refuse(context, options) is { } refusal)
                await refusal.ExecuteAsync(context);
            else
                await next();
        });
        app.MapMcp(Path);
    }

    private static IResult? Refuse(HttpContext context, EditorOptions options)
    {
        // A page on another site has no business here, even in a browser that knows the password.
        var origin = context.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !(Uri.TryCreate(origin, UriKind.Absolute, out var from) &&
                                   from.Authority.Equals(context.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Wrong origin");

        return EditorAuth.Check(context, options, allowBearer: true);
    }
}
