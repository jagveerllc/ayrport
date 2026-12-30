using System.Text.RegularExpressions;

namespace Ayrport.Application.Publishing;

/// <summary>Checks the same portable delivery paths at ZIP inspection and after extraction.</summary>
internal static partial class ArtifactInventory
{
    public static void Validate(ArtifactProfile profile, IReadOnlyCollection<string> files)
    {
        var paths = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (paths.Count != files.Count) throw Collision();
        var previews = profile.Previews.Select(p => p.Slug).ToHashSet(StringComparer.Ordinal);
        foreach (var path in files)
        {
            var parts = path.Split('/');
            if (!PackagePath.IsSafe(path) || parts.Any(UnsafeName) || IsCredential(parts[^1]) ||
                path != GamePackageManifest.FileName && parts.Contains(GamePackageManifest.FileName, StringComparer.OrdinalIgnoreCase))
                throw new PackageRejectedException(PackageRejections.UnsafePath, "Use only portable public release paths.");

            // A directory may occur in many paths, but every occurrence must have exactly the same spelling.
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
            {
                var folder = path[..slash];
                if (paths.Contains(folder) || folders.TryGetValue(folder, out var previous) && folder != previous)
                    throw Collision();
                folders.Add(folder);
            }

            if (!parts[0].Equals("previews", StringComparison.OrdinalIgnoreCase)) continue;
            if (parts.Length < 3 || parts[0] != "previews" || !previews.Contains(parts[1]) ||
                GamePackageInspector.ReservedPath([string.Join('/', parts, 2, parts.Length - 2)]) is not null)
                throw new PackageRejectedException(PackageRejections.InvalidManifest, "Unexpected preview file.");
        }

        foreach (var slug in previews)
        {
            var entry = $"previews/{slug}/{GamePackageManifest.EntryPoint}";
            if (!paths.TryGetValue(entry, out var actual) || actual != entry)
                throw new PackageRejectedException(PackageRejections.InvalidManifest, "Each preview needs its own index.html.");
        }
    }

    internal static bool UnsafeName(string name) =>
        name[0] is '.' or ' ' || name[^1] is '.' or ' ' ||
        name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.' or ' ')) ||
        PrivateName().IsMatch(name);

    [GeneratedRegex(@"\A(?:node_modules|id_rsa|id_ed25519|id_ecdsa|thumbs\.db|__macosx|ayrport-(?:desktop-)?upload\.py)\z|\.(?:pem|key|p12|pfx|kdbx|jks|keystore|sqlite3?|tfstate|(?:js|mjs|css)\.map)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PrivateName();

    internal static bool IsCredential(string name) =>
        (!name.Contains('.') || Path.GetExtension(name).ToLowerInvariant() is ".json" or ".txt" or ".yaml" or ".yml" or ".ini" or ".env") &&
        Credentials().IsMatch(name);

    [GeneratedRegex(@"(?:\A|[-_.])(?:creds|credentials?|secrets?|service[-_]?account|private[-_]?key|env)(?:\z|[-_.])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Credentials();

    private static PackageRejectedException Collision() =>
        new(PackageRejections.DuplicatePath, "Release paths collide or disagree on casing.");
}
