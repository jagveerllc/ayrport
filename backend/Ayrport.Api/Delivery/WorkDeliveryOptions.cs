using Microsoft.Extensions.Options;

namespace Ayrport.Api.Delivery;

/// <summary>
/// The <c>WorkDelivery</c> configuration section: where works are served. Each launch gets its own origin,
/// <c>{Scheme}://g-l&lt;launch-id&gt;.{RootDomain}[:{Port}]</c>, framed only by <see cref="AppOrigin"/>.
/// </summary>
public sealed class WorkDeliveryOptions
{
    public const string SectionName = "WorkDelivery";

    public bool Enabled { get; set; }

    /// <summary>The parent domain of every work origin, for example <c>games.example.com</c>.</summary>
    public string RootDomain { get; set; } = "";

    public string Scheme { get; set; } = "https";

    /// <summary>The public port of work origins, when it isn't the scheme's default.</summary>
    public int? Port { get; set; }

    /// <summary>The app's origin: the only frame ancestor of work content.</summary>
    public string AppOrigin { get; set; } = "";

    /// <summary>Operator-approved public library bytes. Empty keeps every file launch-private.</summary>
    public SharedLibraryOptions[] SharedLibraries { get; set; } = [];

    /// <summary>Turn off redirects while rolling out the shared origin and its policy across replicas.</summary>
    public bool RedirectSharedLibraries { get; set; } = true;

    public string NormalizedRootDomain => (RootDomain ?? "").Trim().ToLowerInvariant();
    public string NormalizedAppOrigin => (AppOrigin ?? "").TrimEnd('/');
}

/// <summary>
/// A pin for one redistributable binary or self-contained script. Only the digest identifies the
/// approved bytes. The label is for operators and is never part of a URL or storage key.
/// </summary>
public sealed class SharedLibraryOptions
{
    public string Name { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Kind { get; set; } = "";

    internal string Path => $"/_shared/{Sha256}/library.{(Kind == "wasm" ? "wasm" : "js")}";
    internal string MediaType => Kind == "wasm" ? "application/wasm" : "application/javascript";

    internal bool MatchesType(string path) =>
        Kind == "wasm" ? path.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase)
            : path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
              path.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// When delivery is enabled, fails startup without a root domain, an exact app origin, or HTTPS (HTTP only in
/// Development). The app's own host must not be a work host, or its API would be refused there.
/// </summary>
public sealed class WorkDeliveryOptionsValidator(IHostEnvironment environment) : IValidateOptions<WorkDeliveryOptions>
{
    public ValidateOptionsResult Validate(string? name, WorkDeliveryOptions options)
    {
        var failures = new List<string>();
        ValidateLibraries(options.SharedLibraries, failures);
        if (options.Port is < 1 or > 65535)
            failures.Add("WorkDelivery:Port must be between 1 and 65535 when set.");
        if (!options.Enabled)
            return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);

        var root = options.NormalizedRootDomain;
        var appOrigin = options.NormalizedAppOrigin;
        if (string.IsNullOrWhiteSpace(root) || root.Contains('/') || root.Contains(':') ||
            Uri.CheckHostName(root) != UriHostNameType.Dns)
            failures.Add("WorkDelivery:RootDomain must be a DNS name such as games.example.com.");
        if (options.Scheme != "https" && !(environment.IsDevelopment() && options.Scheme == "http"))
            failures.Add("WorkDelivery:Scheme must be 'https' ('http' only in Development).");
        if (!Uri.TryCreate(appOrigin, UriKind.Absolute, out var origin) ||
            origin.GetLeftPart(UriPartial.Authority) != appOrigin)
            failures.Add("WorkDelivery:AppOrigin must be the app's origin, such as https://app.example.com.");
        else if (origin.Scheme != Uri.UriSchemeHttps && !(environment.IsDevelopment() && origin.Scheme == Uri.UriSchemeHttp))
            failures.Add("WorkDelivery:AppOrigin must be HTTPS (HTTP only in Development).");
        else if (root.Length > 0 && ("." + origin.Host).EndsWith("." + root, StringComparison.OrdinalIgnoreCase))
            failures.Add("WorkDelivery:AppOrigin must not be WorkDelivery:RootDomain or under it: game code runs there.");

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateLibraries(SharedLibraryOptions[]? libraries, List<string> failures)
    {
        if (libraries is null)
        {
            failures.Add("WorkDelivery:SharedLibraries must be an array of library pins.");
            return;
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < libraries.Length; i++)
        {
            var key = $"WorkDelivery:SharedLibraries:{i}";
            var pin = libraries[i];
            if (pin is null)
            {
                failures.Add($"{key} must have a Name, Sha256 and Kind.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(pin.Name) || pin.Name.Length > 128 || pin.Name.Trim() != pin.Name ||
                pin.Name.Any(char.IsControl) || !names.Add(pin.Name))
                failures.Add($"{key}:Name must be a unique, trimmed label of 1 to 128 printable characters.");
            if (pin.Sha256 is not { Length: 64 } || !pin.Sha256.All(char.IsAsciiHexDigitLower) ||
                !hashes.Add(pin.Sha256))
                failures.Add($"{key}:Sha256 must be a unique SHA-256 digest of 64 lowercase hex characters.");
            if (pin.Kind is not ("wasm" or "javascript"))
                failures.Add($"{key}:Kind must be 'wasm' or 'javascript'.");
        }
    }
}
