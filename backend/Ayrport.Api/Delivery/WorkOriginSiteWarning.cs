namespace Ayrport.Api.Delivery;

/// <summary>
/// Warns at startup when work origins are on the app's own site (its registrable domain), such as
/// <c>app.example.com</c> and <c>games.example.com</c>. Every launch is an origin of its own there too, so storage stays
/// apart. Cookies don't: a script can set one for the whole site, and the app's requests then carry it. Browsers also give
/// each site, not each origin, its own renderer process, so a work on the app's site can share a process with the app, which
/// holds the person's token.
/// Production deployments should serve works from a registrable domain of their own (docs/self-hosting.md).
/// </summary>
public sealed class WorkOriginSiteWarning(WorkDeliverySettings delivery, ILogger<WorkOriginSiteWarning> logger)
    : IHostedService
{
    /// <summary>Second-level labels of two-label public suffixes (<c>co.uk</c>, <c>com.au</c>) under a country code.</summary>
    private static readonly HashSet<string> CountrySecondLevels =
        new(["ac", "co", "com", "edu", "gov", "ltd", "ne", "net", "or", "org", "plc"], StringComparer.Ordinal);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (delivery.Enabled && delivery.Scheme == "https" &&
            SharedSite(delivery.RootDomain, delivery.AppOrigin) is { } site)
            logger.LogWarning(
                "WorkDelivery:RootDomain {RootDomain} is on the app's own site ({Site}), so games can set cookies that the " +
                "app's requests carry, and browsers may run games in the app's process. Serve games from a registrable " +
                "domain of their own (see the self-hosting guide)",
                delivery.RootDomain, site);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// The site the work root domain shares with the app's host (their common parent of at least two labels), or
    /// null. Without the public suffix list, a common parent such as <c>co.uk</c> counts as no site.
    /// </summary>
    public static string? SharedSite(string rootDomain, string appOrigin)
    {
        if (!Uri.TryCreate(appOrigin, UriKind.Absolute, out var app) || app.HostNameType != UriHostNameType.Dns)
            return null;
        var work = rootDomain.Trim().TrimEnd('.').ToLowerInvariant().Split('.');
        var host = app.Host.TrimEnd('.').ToLowerInvariant().Split('.');
        var common = 0;
        while (common < work.Length && common < host.Length &&
               work[^(common + 1)] == host[^(common + 1)] && work[^(common + 1)].Length > 0)
            common++;
        if (common < 2)
            return null;
        if (common == 2 && work[^1].Length == 2 && CountrySecondLevels.Contains(work[^2]))
            return null;
        return string.Join('.', work[^common..]);
    }
}
