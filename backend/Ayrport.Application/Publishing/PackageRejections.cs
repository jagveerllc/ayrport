using System.Text.Json.Serialization;

namespace Ayrport.Application.Publishing;

/// <summary>
/// A package refused for a reason the publisher can act on. <see cref="Code"/> is one of the fixed
/// <see cref="PackageRejections"/> codes; the message is for logs and tests only: the publisher reads
/// <see cref="PackageRejections.Explain"/>.
/// </summary>
/// <param name="file">The path in the package that it is about.</param>
public sealed class PackageRejectedException(string code, string message, string? file = null) : Exception(message)
{
    public string Code { get; } = code;
    public string? File { get; } = file is null ? null : PackagePath.Shown(file);
}

/// <summary>
/// The processor's answer for a package it refused, alone in its output (its directory locally, its TAR in a Job): one
/// of the <see cref="PackageRejections"/> codes, and the path in the package that it is about.
/// </summary>
public sealed record PackageRejection(string Code,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? File = null)
{
    public const string FileName = "package-rejection.json";
}

/// <summary>
/// The upload failure reasons the studio explains (docs/contracts.md, "Upload failure reasons"). The processor reads
/// untrusted input, so it reports only one of these codes, never text of its own, and the trusted side accepts a
/// code only when it is in this list: anything else is <see cref="InvalidPackage"/>. The name of a file in the package can
/// come with it, which is shown as such (<see cref="PackagePath.Shown"/>) and only to people who edit the title.
/// </summary>
public static class PackageRejections
{
    /// <summary>Not a ZIP archive the processor can read (another format, or damaged).</summary>
    public const string NotZip = "package-not-zip";

    /// <summary>More than <see cref="WorkPackageInspector.MaxArchiveBytes"/> of ZIP.</summary>
    public const string TooLarge = "package-too-large";

    /// <summary>More than <see cref="WorkPackageInspector.MaxExpandedBytes"/> once expanded.</summary>
    public const string ExpandsTooLarge = "package-expands-too-large";

    /// <summary>More than <see cref="WorkPackageInspector.MaxFiles"/> files or
    /// <see cref="WorkPackageInspector.MaxEntries"/> entries.</summary>
    public const string TooManyFiles = "package-too-many-files";

    /// <summary>A path or name that not every browser, file system and page can use (<see cref="PackagePath.Refusal"/>).</summary>
    public const string UnsafePath = "package-unsafe-path";

    /// <summary>A name that keys, passwords, databases, source maps or development folders have.</summary>
    public const string PrivateFile = "package-private-file";

    /// <summary>Two entries with the same path, or paths that differ only in case.</summary>
    public const string DuplicatePath = "package-duplicate-path";

    /// <summary>A symbolic link or another special file.</summary>
    public const string Link = "package-link";

    /// <summary>No <c>index.html</c> at the root (or in the single top-level folder).</summary>
    public const string MissingIndex = "package-missing-index";

    /// <summary><c>index.html</c> is in a subfolder, beside other entries at the root.</summary>
    public const string IndexInSubfolder = "package-index-in-subfolder";

    /// <summary>A <c>ayrport-game.json</c> that isn't a supported manifest.</summary>
    public const string InvalidManifest = "package-invalid-manifest";

    /// <summary>
    /// A file at a path Ayrport keeps for itself: one the processor writes (<c>release-inventory.json</c>) or one a
    /// work host answers itself (<see cref="WorkPackageInspector.ReservedPath"/>).
    /// </summary>
    public const string ReservedName = "package-reserved-name";

    /// <summary>The processor's output didn't pass the trusted checks, or named no known reason.</summary>
    public const string InvalidPackage = "invalid-package";

    /// <summary>The check didn't finish (trusted side, not the processor's answer): uploading again usually works.</summary>
    public const string ProcessingFailed = "processing-failed";

    /// <summary>Keeping the result would pass the workspace's storage for releases and media (trusted side).</summary>
    public const string RetainedQuotaExceeded = "retained-quota-exceeded";

    /// <summary>The workspace or the uploader could no longer publish when the upload was checked (trusted side).</summary>
    public const string PublishingEnded = "publishing-ended";

    /// <summary>The upload waited too long to be checked (trusted side).</summary>
    public const string UploadExpired = "upload-expired";

    /// <summary>The title was deleted while its upload waited (trusted side).</summary>
    public const string WorkRetired = "work-retired";

    private static readonly HashSet<string> Known =
    [
        NotZip, TooLarge, ExpandsTooLarge, TooManyFiles, UnsafePath, PrivateFile, DuplicatePath, Link,
        MissingIndex, IndexInSubfolder, InvalidManifest, ReservedName
    ];

    /// <summary>The codes a processor may report, in the order the docs list them.</summary>
    public static IReadOnlyCollection<string> Codes => Known;

    /// <summary>The code a processor reported, when it is a known one; otherwise <see cref="InvalidPackage"/>.</summary>
    public static string Accept(string? code) => code is not null && Known.Contains(code) ? code : InvalidPackage;

    /// <summary>What is wrong and what to change. The studio and the upload scripts show it as it is.</summary>
    /// <param name="file">The file it is about, when that is known.</param>
    public static string Explain(string code, string? file = null) => code switch
    {
        NotZip => "This isn't a ZIP archive Ayrport can read, or it is damaged. Compress your export as a standard .zip.",
        TooLarge => "The ZIP is larger than 256 MiB. Leave out source files and unused assets, and compress large audio and video.",
        ExpandsTooLarge => "The build is larger than 512 MiB once unzipped. Remove files it doesn't load, and use compressed formats for textures, audio and video.",
        TooManyFiles => "The ZIP has more than 2,000 files, or 4,000 entries counting folders. Pack small assets together and leave out files the build doesn't load.",
        UnsafePath => $"{Named(file)} has a name that can't be used. Names don't start or end with a dot or a space, have no < > : \" | ? * \\ # % or invisible characters, and aren't too long. Rename it, and make the ZIP again from the export folder.",
        PrivateFile => $"{Named(file)} has the name of a key, a password file, a database, a source map or a development folder. Everything in the ZIP is public, so leave it out. Rename it if the build needs it.",
        DuplicatePath => $"{Named(file)} is there twice, differs from another path only in upper and lower case, or is a file and a folder. Rename one of them.",
        Link => $"{Named(file)} is a symbolic link or another special file. Put a copy of the real file in its place.",
        MissingIndex => "There is no index.html at the top of the ZIP, or inside its only folder. The start page must have that name, in lowercase.",
        IndexInSubfolder => "index.html is in a folder with other files or folders beside it. ZIP the contents of that folder, or the folder alone.",
        InvalidManifest => "Check ayrport-game.json, its preview folders and the release schema used when uploading.",
        ReservedName => $"{Named(file)} is at a path that Ayrport keeps for itself, such as api, mcp or health at the top. Rename or move it.",
        ProcessingFailed => "Ayrport couldn't finish checking the package. This is usually temporary: upload it again in a few minutes.",
        RetainedQuotaExceeded => "The workspace's storage is full. Delete versions you no longer need, then upload again.",
        PublishingEnded => "The workspace's plan ended or your role changed before the upload was checked, so it couldn't be saved. Once you can publish here, upload it again.",
        UploadExpired => "The upload waited too long to be checked. Upload it again.",
        WorkRetired => "This title was deleted. Create a new one to upload this build.",
        _ => "The package didn't pass Ayrport's checks. Check that it is a web export with index.html at the top, and upload it again."
    };

    private static string Named(string? file) => file is null ? "A file in the ZIP" : $"“{file}”";
}
