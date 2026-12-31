using Microsoft.Extensions.Options;

namespace Ayrport.Api.Delivery;

/// <summary>Game origins from <see cref="GameDeliveryOptions"/>, which <see cref="GameDeliveryOptionsValidator"/> checked.</summary>
public sealed class GameDeliverySettings
{
    public bool Enabled { get; }
    public string RootDomain { get; }
    public string Scheme { get; }
    public int? Port { get; }
    public string AppOrigin { get; }
    internal string PracticeHost => "practice." + RootDomain;
    internal string PracticeOrigin => $"{Scheme}://{PracticeHost}" + (Port is { } port ? $":{port}" : "");
    internal string SharedHost => "shared." + RootDomain;
    internal string SharedOrigin => $"{Scheme}://{SharedHost}" + (Port is { } port ? $":{port}" : "");
    internal IReadOnlyDictionary<string, SharedLibraryOptions> SharedLibraries { get; }
    internal bool RedirectSharedLibraries { get; }
    /// <summary>The first library of each kind, which browsers fetch before their first game needs it.</summary>
    internal IReadOnlyList<string> LibrariesAhead { get; }
    /// <summary>The Content-Security-Policy of a game's own files.</summary>
    internal string ContentPolicy { get; }
    /// <summary>The Content-Security-Policy of every other answer on a game host that has none of its own: a refusal.</summary>
    internal string RefusalPolicy { get; }
    /// <summary>
    /// The Connection-Allowlist of every answer on a game host: the launch's own origin and the approved libraries.
    /// </summary>
    internal string Connections { get; }

    public GameDeliverySettings(IOptions<GameDeliveryOptions> options)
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

        // A fetch may follow the redirect for either type. Only a script pin needs script-src.
        // The bootstrap and worker policies do not change. blob: and data: are the game's own memory, which
        // loaders fetch (Three.js reads the textures of a .glb file so); neither reaches the network. A frame inside a
        // game is only ever such memory too: frame-ancestors lets nobody but the app frame a file.
        var shared = SharedLibraries.Count > 0 ? $" {SharedOrigin}/_shared/" : "";
        var scripts = config.SharedLibraries.Any(pin => pin.Kind == "javascript") ? shared : "";
        ContentPolicy = $"default-src 'self' data: blob:; script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'{scripts}; " +
            $"style-src 'self' 'unsafe-inline'; connect-src 'self' blob: data:{shared}; frame-src blob: data:; " +
            $"frame-ancestors {AppOrigin}; worker-src 'self' blob:; base-uri 'none'; object-src 'none'; form-action 'none'";
        RefusalPolicy = $"default-src 'none'; frame-ancestors {AppOrigin}; base-uri 'none'; form-action 'none'; sandbox";
        // A browser that knows this header refuses redirects unless they are allowed, and then checks only where a request
        // starts. Both origins are ours, and the only redirect on them is the one to a library.
        Connections = SharedLibraries.Count > 0
            ? $"(response-origin \"{SharedOrigin}/_shared/*\");redirects=allow" : "(response-origin)";
    }

    public bool IsGameHost(string host) => Enabled &&
        host.EndsWith("." + RootDomain, StringComparison.OrdinalIgnoreCase);

    public bool TryGameHost(string host, out Guid launchId)
    {
        launchId = Guid.Empty;
        if (!IsGameHost(host)) return false;
        var suffix = "." + RootDomain;
        var label = host[..^suffix.Length];
        // A new origin per launch isolates cookies, storage and previously installed workers.
        return label.StartsWith("g-l", StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(label[3..], "N", out launchId);
    }

    public string Origin(Guid launchId) => Enabled
        ? $"{Scheme}://g-l{launchId:N}.{RootDomain}" + (Port is { } port ? $":{port}" : "")
        : throw new InvalidOperationException("Game delivery is disabled.");
}
