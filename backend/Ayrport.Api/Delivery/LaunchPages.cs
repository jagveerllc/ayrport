using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Endpoints;
using Ayrport.Application.Delivery;

namespace Ayrport.Api.Delivery;

/// <summary>
/// Ayrport's own pages at the addresses of works (<c>Pages/</c>). They are in <c>/__ayr/</c>, where no work has a file (ZIP-15), and
/// each start has them in a folder with a name that nobody can guess, so that no work can leave a cookie for another one's.
/// <list type="bullet">
/// <item><c>open</c> takes the one-use ticket out of the address before anything of the work runs, trades it for the session and
/// tells the app. The app then leads the frame to the work's own page.</item>
/// <item><c>worker.js</c> is the service worker that sends the session along.</item>
/// <item><c>close</c> has the browser forget the address, after the work.</item>
/// <item><c>clean</c> is on a host that all starts have in common and comes before <c>open</c>. It takes away the cookies that works left for each other.</item>
/// <item><c>ahead</c> is there too. The app opens it out of sight, once a day, to load what most works start with.</item>
/// </list>
/// </summary>
public sealed class LaunchPages
{
    private const string Folder = "/__ayr/{key}";
    public const string Open = Folder + "/open";
    public const string Session = Folder + "/session";
    public const string Worker = Folder + "/worker.js";
    public const string Close = Folder + "/close";
    /// <summary>The pages on the starts' common host. Each has another address when anything of it changes.</summary>
    public const string Shared = "/__ayr/{name}";

    private readonly (string Html, string Policy) open;
    private readonly Dictionary<string, (string Html, string Policy)> shared = [];
    private readonly string worker, workerPolicy;
    private readonly bool ownSite;

    public LaunchPages(WorkDeliverySettings delivery)
    {
        open = Page("open", delivery, "connect-src 'self'; worker-src 'self'; ");
        worker = Read("worker");
        workerPolicy = delivery.WorkerPolicy;
        ownSite = delivery.OwnSite;
        CleanAddress = Share("clean", "");
        AheadAddress = delivery.LibrariesAhead.Count > 0 ? Share("ahead", $"connect-src {delivery.SharedOrigin}/_shared/; ") : null;

        string Share(string name, string rights)
        {
            var page = Page(name, delivery, rights);
            name += "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(page.Html + page.Policy)))[..12];
            shared[name] = page;
            return delivery.StartOrigin + Shared.Replace("{name}", name, StringComparison.Ordinal);
        }
    }

    /// <summary>The whole address of <c>clean</c>.</summary>
    public string CleanAddress { get; }

    /// <summary>The whole address of <c>ahead</c>, or null when works have nothing in common.</summary>
    public string? AheadAddress { get; }

    /// <summary>The whole address of a new start's <c>open</c>. A browser sends no server what comes after the <c>#</c>.</summary>
    public static string Address(string origin, string ticket) =>
        origin + Open.Replace("{key}", LaunchTokens.Create(), StringComparison.Ordinal) + "#" + Uri.EscapeDataString(ticket);

    /// <summary>Whether this is the address of <c>worker.js</c>, the only service worker that a work's address has.</summary>
    internal static bool IsWorker(PathString path) =>
        path.Value!.Split('/') is ["", "__ayr", { Length: > 0 }, "worker.js"];

    /// <summary>A start begins without cookies. The header is about the whole site, so only where works have one of their own.</summary>
    public IResult ShowOpen(HttpContext http)
    {
        if (ownSite) http.Response.Headers["Clear-Site-Data"] = "\"cookies\"";
        return Show(http, open);
    }

    public IResult ShowShared(HttpContext http, string name)
    {
        if (!shared.TryGetValue(name, out var page)) return ApiProblems.NotFound();
        http.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        return Show(http, page);
    }

    public IResult SendWorker(HttpContext http)
    {
        http.Response.Headers.ContentSecurityPolicy = workerPolicy;
        http.Response.Headers["Service-Worker-Allowed"] = "/";
        return Results.Content(worker, "text/javascript; charset=utf-8");
    }

    /// <summary>Takes the worker and all that the work stored. Not the cookies, which would be those of other works too.</summary>
    public static IResult ShowClose(HttpContext http)
    {
        http.Response.Headers["Clear-Site-Data"] = "\"storage\"";
        return Results.Content("<!doctype html><title>Ayrport</title>", "text/html; charset=utf-8");
    }

    private static IResult Show(HttpContext http, (string Html, string Policy) page)
    {
        http.Response.Headers.ContentSecurityPolicy = page.Policy;
        return Results.Content(page.Html, "text/html; charset=utf-8");
    }

    private static (string Html, string Policy) Page(string name, WorkDeliverySettings delivery, string rights)
    {
        var script = Read(name)
            .Replace("__APP_ORIGIN__", JsonSerializer.Serialize(delivery.AppOrigin), StringComparison.Ordinal)
            .Replace("__DOMAINS__", JsonSerializer.Serialize(delivery.CookieDomains), StringComparison.Ordinal)
            .Replace("__OWN_SITE__", delivery.OwnSite ? "true" : "false", StringComparison.Ordinal)
            .Replace("__LIBRARIES__", JsonSerializer.Serialize(delivery.LibrariesAhead), StringComparison.Ordinal);
        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
        return ("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">" +
            "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
            "<meta name=\"color-scheme\" content=\"dark light\"><title>Ayrport</title></head>" +
            $"<body><script>{script}</script></body></html>",
            $"default-src 'none'; script-src 'sha256-{hash}'; {rights}frame-ancestors {delivery.AppOrigin}; " +
            "base-uri 'none'; form-action 'none'; sandbox allow-scripts allow-same-origin");
    }

    private static string Read(string name)
    {
        using var stream = typeof(LaunchPages).Assembly.GetManifestResourceStream($"Ayrport.Api.Delivery.Pages.{name}.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
