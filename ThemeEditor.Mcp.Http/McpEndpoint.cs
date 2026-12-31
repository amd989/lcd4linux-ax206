using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ThemeEditor.Mcp;

/// <summary>
/// The theme tools for MCP clients that connect over HTTP. The tools write themes
/// but can't apply one, so nothing they save runs until the user picks it.
/// </summary>
public static class McpEndpoint
{
    public const string Path = "/mcp";

    public static void AddServices(IServiceCollection services, ThemeFolders folders) =>
        services.AddThemeTools(folders)
            // Each request stands alone. Unsaved themes are kept by ThemeStudio, not by a session.
            .WithHttpTransport(http => http.Stateless = true);

    /// <param name="signIn">Says why a request may not use the tools, or returns null when it may.</param>
    public static void Map(WebApplication app, Func<HttpContext, IResult?> signIn)
    {
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(Path) && (RefuseOrigin(context) ?? signIn(context)) is { } refusal)
                await refusal.ExecuteAsync(context);
            else
                await next();
        });
        app.MapMcp(Path);
    }

    /// <summary>Whether an Authorization header carries this secret as a bearer token.</summary>
    public static bool HasToken(string header, string secret)
    {
        const string scheme = "Bearer ";
        return header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) && SameSecret(header[scheme.Length..].Trim(), secret);
    }

    public static bool SameSecret(string given, string expected) =>
        // Compare hashes so the time taken doesn't depend on where the strings differ.
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));

    /// <summary>A page on another site has no business here, even in a browser that knows the password.</summary>
    private static IResult? RefuseOrigin(HttpContext context)
    {
        var origin = context.Request.Headers.Origin.ToString();
        return origin.Length == 0 || (Uri.TryCreate(origin, UriKind.Absolute, out var from) &&
                                      from.Authority.Equals(context.Request.Host.Value, StringComparison.OrdinalIgnoreCase))
            ? null
            : Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Wrong origin");
    }
}
