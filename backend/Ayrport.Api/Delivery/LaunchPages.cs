using System.Text.Json;
using Ayrport.Application.Delivery;

namespace Ayrport.Api.Delivery;

/// <summary>
/// The first page at a launch's address (<c>Pages/open.html</c>): it takes the one-use ticket out of the address before anything of
/// the work runs, trades it for the session's cookie and tells the app. The app then leads the frame to the work's own page.
/// </summary>
public static class LaunchPages
{
    public const string Open = "/__ayr/open";
    public const string Session = "/__ayr/session";

    private static readonly string Page = Read();

    /// <summary>The whole address of the page. A browser sends no server what comes after the <c>#</c>.</summary>
    public static string Address(string origin, string ticket) => $"{origin}{Open}#{Uri.EscapeDataString(ticket)}";

    public static IResult Show(HttpContext http, WorkDeliverySettings delivery)
    {
        var nonce = LaunchTokens.Create();
        http.Response.Headers.ContentSecurityPolicy =
            $"default-src 'none'; script-src 'nonce-{nonce}'; connect-src 'self'; frame-ancestors {delivery.AppOrigin}; " +
            "base-uri 'none'; form-action 'none'; sandbox allow-scripts allow-same-origin";
        return Results.Content(Page.Replace("__NONCE__", nonce, StringComparison.Ordinal)
            .Replace("__APP_ORIGIN__", JsonSerializer.Serialize(delivery.AppOrigin), StringComparison.Ordinal),
            "text/html; charset=utf-8");
    }

    private static string Read()
    {
        using var stream = typeof(LaunchPages).Assembly.GetManifestResourceStream("Ayrport.Api.Delivery.Pages.open.html")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
