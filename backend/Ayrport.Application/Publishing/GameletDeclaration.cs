using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Ayrport.Application.Publishing;

/// <summary>Verified metadata for a preview slot. A slug never supplies an arbitrary launch URL.</summary>
public sealed partial record GameletDeclaration(string Slug, string Title, string Objective, int DurationSeconds,
    string? AchievementId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RouteId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Suitability = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ContentNotes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Mode = null)
{
    public const int MaxCount = 20;

    // Domain-separated and release-bound, including the actual verified files and the route to the complete work.
    // Identical metadata, a reused slug or even reuploading an identical archive cannot carry an approval forward.
    public string PreviewDigest(Guid releaseId, ProcessedPackage package)
    {
        if (Mode is null) throw new InvalidOperationException("A preview needs a mode.");
        var prefix = $"previews/{Slug}/";
        var files = package.Files.Where(f => f.Path.StartsWith(prefix, StringComparison.Ordinal))
            .OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        if (!files.Any(f => f.Path == prefix + GamePackageManifest.EntryPoint && f.Bytes > 0))
            throw Invalid("Each preview needs a nonempty index.html.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            scope = "ayrport:preview:v3", releaseId, package.ArchiveSha256, Slug, Mode, Title,
            Objective, DurationSeconds, RouteId, files
        });
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    // All fields are single-line. Include every displayed field and permitted reward in the reviewed revision.
    public string Digest()
    {
        if (Mode is not null) throw new InvalidOperationException("A preview digest needs verified files.");
        // Keep the existing project digest stable and bind a story's approval to its destination and advisory.
        var fields = RouteId is null
            ? FormattableString.Invariant($"ayrport:project:v1\n{Slug}\n{Title}\n{Objective}\n{DurationSeconds}\n{AchievementId}")
            : FormattableString.Invariant($"ayrport:excerpt:v1\n{Slug}\n{Title}\n{DurationSeconds}\n{RouteId}\n{Suitability}\n{ContentNotes}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fields)));
    }

    [GeneratedRegex(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z", RegexOptions.NonBacktracking)]
    private static partial Regex ValidSlug();

    internal static bool IsSlug([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? value) =>
        value is { Length: > 0 and <= 64 } && ValidSlug().IsMatch(value);

    private static PackageRejectedException Invalid(string message) =>
        new(PackageRejections.InvalidManifest, message);
}
