namespace Ayrport.Application.Publishing;

/// <summary>Checks the same portable delivery paths at ZIP inspection and after extraction.</summary>
internal static class ArtifactInventory
{
    public static void Validate(ArtifactProfile profile, IReadOnlyCollection<string> files)
    {
        var paths = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (paths.Count != files.Count) throw Collision(null);
        var previews = profile.Previews.Select(p => p.Slug).ToHashSet(StringComparer.Ordinal);
        foreach (var path in files)
        {
            var parts = path.Split('/');
            if (PackagePath.Refusal(path) is { } refusal)
                throw new PackageRejectedException(refusal, "Use only portable public release paths.", path);
            if (path != GamePackageManifest.FileName && parts.Contains(GamePackageManifest.FileName, StringComparer.OrdinalIgnoreCase))
                throw new PackageRejectedException(PackageRejections.ReservedName, "The manifest is only at the root.", path);

            // A directory may occur in many paths, but every occurrence must have exactly the same spelling.
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
            {
                var folder = path[..slash];
                if (paths.Contains(folder) || folders.TryGetValue(folder, out var previous) && folder != previous)
                    throw Collision(path);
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

    private static PackageRejectedException Collision(string? path) =>
        new(PackageRejections.DuplicatePath, "Release paths collide or disagree on casing.", path);
}
