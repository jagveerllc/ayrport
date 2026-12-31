using Microsoft.Extensions.Options;

namespace Ayrport.Api.Delivery;

/// <summary>Work origins from <see cref="WorkDeliveryOptions"/>, which <see cref="WorkDeliveryOptionsValidator"/> checked.</summary>
public sealed class WorkDeliverySettings
{
    public bool Enabled { get; }
    public string RootDomain { get; }
    public string Scheme { get; }
    public int? Port { get; }
    public string AppOrigin { get; }
    /// <summary>The host of the approved libraries, which a cache can stand in front of.</summary>
    internal string SharedHost => "shared." + RootDomain;
    internal string SharedOrigin => Origin(SharedHost);
    /// <summary>The host of the pages before a start (<see cref="LaunchPages"/>).</summary>
    internal string StartHost => "start." + RootDomain;
    internal string StartOrigin => Origin(StartHost);
    internal IReadOnlyDictionary<string, SharedLibraryOptions> SharedLibraries { get; }
    internal bool RedirectSharedLibraries { get; }
    /// <summary>The first library of each kind, which browsers load before their first work needs it.</summary>
    internal IReadOnlyList<string> LibrariesAhead { get; }
    /// <summary>The Content-Security-Policy of a work's own files.</summary>
    internal string ContentPolicy { get; }
    /// <summary>The Content-Security-Policy of Ayrport's own service worker (<see cref="LaunchPages"/>).</summary>
    internal string WorkerPolicy { get; }
    /// <summary>
    /// The domains on which works can leave cookies for each other: the works' own and those above it, as long as the app isn't
    /// under them too. The app's site can have cookies of other services.
    /// </summary>
    internal IReadOnlyList<string> CookieDomains { get; }
    /// <summary>Whether works have a site of their own (<see cref="WorkOriginSiteWarning"/>), so that no cookie on it is the app's.</summary>
    internal bool OwnSite { get; }
    /// <summary>
    /// The Connection-Allowlist of every answer on a work host: the launch's own origin and the approved libraries.
    /// </summary>
    internal string Connections { get; }

    public WorkDeliverySettings(IOptions<WorkDeliveryOptions> options)
    {
        var config = options.Value;
        Enabled = config.Enabled;
        RootDomain = config.NormalizedRootDomain;
        Scheme = config.Scheme;
        Port = config.Port;
        AppOrigin = config.NormalizedAppOrigin;
        SharedLibraries = config.SharedLibraries.ToDictionary(pin => pin.Sha256, StringComparer.Ordinal);
        RedirectSharedLibraries = config.RedirectSharedLibraries && SharedLibraries.Count > 0;
        LibrariesAhead = Enabled && RedirectSharedLibraries
            ? [.. config.SharedLibraries.DistinctBy(pin => pin.Kind).Select(pin => SharedOrigin + pin.Path)] : [];

        // The policy of the format's player, with frames only for what the work makes itself, and the engine files: a fetch may
        // follow the redirect for either kind, and only a script pin needs script-src. blob: and data: are the work's own memory,
        // which loaders fetch.
        var shared = SharedLibraries.Count > 0 ? $" {SharedOrigin}/_shared/" : "";
        var scripts = config.SharedLibraries.Any(pin => pin.Kind == "javascript") ? shared : "";
        ContentPolicy = string.Join("; ",
            "default-src 'none'",
            $"script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval' blob:{scripts}",
            "style-src 'self' 'unsafe-inline' blob: data:",
            "img-src 'self' blob: data:",
            "media-src 'self' blob: data:",
            "font-src 'self' blob: data:",
            $"connect-src 'self' blob: data:{shared}",
            "worker-src 'self'",
            "frame-src blob:",
            "object-src 'none'",
            "base-uri 'self'",
            "form-action 'none'",
            $"frame-ancestors 'self' {AppOrigin}",
            $"sandbox {WorkHeaders.Sandbox}");
        WorkerPolicy = $"default-src 'none'; connect-src 'self'{shared}";
        CookieDomains = [.. DomainsApart(RootDomain, AppOrigin)];
        OwnSite = WorkOriginSiteWarning.SharedSite(RootDomain, AppOrigin) is null;
        // A browser that knows this header refuses redirects unless they are allowed, and then checks only where a request
        // starts. Both origins are ours, and the only redirect on them is the one to a library.
        Connections = SharedLibraries.Count > 0
            ? $"(response-origin \"{SharedOrigin}/_shared/*\");redirects=allow" : "(response-origin)";
    }

    private string Origin(string host) => $"{Scheme}://{host}" + (Port is { } port ? $":{port}" : "");

    private static IEnumerable<string> DomainsApart(string root, string appOrigin)
    {
        var app = Uri.TryCreate(appOrigin, UriKind.Absolute, out var uri) ? uri.Host : "";
        for (var domain = root; domain.Contains('.', StringComparison.Ordinal); domain = domain[(domain.IndexOf('.') + 1)..])
        {
            if (("." + app).EndsWith("." + domain, StringComparison.OrdinalIgnoreCase)) yield break;
            yield return domain;
        }
    }

    public bool IsWorkHost(string host) => Enabled &&
        host.EndsWith("." + RootDomain, StringComparison.OrdinalIgnoreCase);

    public bool TryWorkHost(string host, out Guid launchId)
    {
        launchId = Guid.Empty;
        if (!IsWorkHost(host)) return false;
        var suffix = "." + RootDomain;
        var label = host[..^suffix.Length];
        // A new origin per launch isolates cookies, storage and previously installed workers.
        return label.StartsWith("g-l", StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(label[3..], "N", out launchId);
    }

    public string Origin(Guid launchId) => Enabled
        ? $"{Scheme}://g-l{launchId:N}.{RootDomain}" + (Port is { } port ? $":{port}" : "")
        : throw new InvalidOperationException("Work delivery is disabled.");
}
