using System.Text.Json;
using Ayrport.Application.Delivery;

namespace Ayrport.Api.Delivery;

/// <summary>
/// The first page on a launch's own origin (<c>Pages/game.html</c> and <c>Pages/gamelet.html</c>): it takes the
/// one-use ticket out of the address before any game code runs, redeems it for the session cookie and moves on.
/// Only the app's origin and a nonce for the message channel go further.
/// </summary>
public static class LaunchPages
{
    private static readonly string GamePage = Read("game");
    private static readonly string GameletPage = Read("gamelet");

    public static IResult Game(HttpContext http, GameDeliverySettings delivery, bool story) =>
        Show(http, delivery, GamePage.Replace("__STATUS__", story ? "Opening your story…" : "Starting your game…",
            StringComparison.Ordinal));

    public static IResult Gamelet(HttpContext http, GameDeliverySettings delivery) => Show(http, delivery, GameletPage);

    /// <summary>
    /// What every answer on a launch's origin carries. An agent cluster (and, where the browser can, a process) per
    /// origin rather than per site, and no document.domain: a game shares nothing with the app or other games even on
    /// the app's own site.
    /// </summary>
    public static void Protect(HttpContext http)
    {
        var headers = http.Response.Headers;
        headers.CacheControl = "no-store";
        headers["Referrer-Policy"] = "no-referrer";
        headers["X-Content-Type-Options"] = "nosniff";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=(), document-domain=()";
        headers["Origin-Agent-Cluster"] = "?1";
    }

    private static IResult Show(HttpContext http, GameDeliverySettings delivery, string page)
    {
        Protect(http);
        var nonce = LaunchTokens.Create();
        http.Response.Headers.ContentSecurityPolicy =
            $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; connect-src 'self'; " +
            $"frame-ancestors {delivery.AppOrigin}; base-uri 'none'; form-action 'none'";
        return Results.Content(page.Replace("__NONCE__", nonce, StringComparison.Ordinal)
            .Replace("__APP_ORIGIN__", JsonSerializer.Serialize(delivery.AppOrigin), StringComparison.Ordinal),
            "text/html; charset=utf-8");
    }

    private static string Read(string page)
    {
        using var stream = typeof(LaunchPages).Assembly
            .GetManifestResourceStream($"Ayrport.Api.Delivery.Pages.{page}.html")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
