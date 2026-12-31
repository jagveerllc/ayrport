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

        bool Has(string path) => paths.TryGetValue(path, out var actual) && actual == path;
        foreach (var preview in profile.Previews)
        {
            var folder = $"previews/{preview.Slug}/";
            if (!Has(folder + GamePackageManifest.EntryPoint))
                throw new PackageRejectedException(PackageRejections.InvalidManifest, "Each preview needs its own index.html.");
            // A shared file has the same address in the preview as in the release, so the folder can't have it too.
            if (preview.Shared?.Any(path => !Has(path) || paths.Contains(folder + path)) == true)
                throw new PackageRejectedException(PackageRejections.InvalidManifest,
                    "A preview can share only files that the release has and its own folder doesn't have.");
        }
    }

    private static PackageRejectedException Collision(string? path) =>
        new(PackageRejections.DuplicatePath, "Release paths collide or disagree on casing.", path);
}
