namespace Ayrport.Api.Delivery;

/// <summary>
/// Warns at startup when game origins are on the app's own site (its registrable domain), such as
/// <c>app.example.com</c> and <c>games.example.com</c>. Cookies and storage stay apart either way (every launch is an
/// origin of its own and Ayrport's cookies are host-only), but browsers give each site, not each origin, its own
/// renderer process, so a game on the app's site can share a process with the app, which holds the person's token.
/// Production deployments should serve games from a registrable domain of their own (docs/self-hosting.md).
/// </summary>
public sealed class GameOriginSiteWarning(GameDeliverySettings delivery, ILogger<GameOriginSiteWarning> logger)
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
                "GameDelivery:RootDomain {RootDomain} is on the app's own site ({Site}), so browsers may run games in " +
                "the app's process. Serve games from a registrable domain of their own, on the Public Suffix List " +
                "so that games can't share cookies (see the self-hosting guide)",
                delivery.RootDomain, site);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// The site the game root domain shares with the app's host (their common parent of at least two labels), or
    /// null. Without the public suffix list, a common parent such as <c>co.uk</c> counts as no site.
    /// </summary>
    public static string? SharedSite(string rootDomain, string appOrigin)
    {
        if (!Uri.TryCreate(appOrigin, UriKind.Absolute, out var app) || app.HostNameType != UriHostNameType.Dns)
            return null;
        var game = rootDomain.Trim().TrimEnd('.').ToLowerInvariant().Split('.');
        var host = app.Host.TrimEnd('.').ToLowerInvariant().Split('.');
        var common = 0;
        while (common < game.Length && common < host.Length &&
               game[^(common + 1)] == host[^(common + 1)] && game[^(common + 1)].Length > 0)
            common++;
        if (common < 2)
            return null;
        if (common == 2 && game[^1].Length == 2 && CountrySecondLevels.Contains(game[^2]))
            return null;
        return string.Join('.', game[^common..]);
    }
}
