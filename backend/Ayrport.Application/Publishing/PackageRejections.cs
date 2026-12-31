using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ayrport.Format;

namespace Ayrport.Application.Publishing;

/// <summary>
/// A file refused for a reason its maker can act on. <see cref="Code"/> is one of the fixed <see cref="PackageRejections"/>
/// codes; the message is for logs and tests only: the maker reads <see cref="PackageRejections.Explain"/>.
/// </summary>
/// <param name="place">The file or the place in the contents list that it is about.</param>
/// <param name="rule">The rule of the Ayrport format that it breaks.</param>
public sealed class PackageRejectedException(string code, string message, string? place = null, string? rule = null) : Exception(message)
{
    public string Code { get; } = code;
    public string? Place { get; } = place is null ? null : PackagePath.Shown(place);
    public string? Rule { get; } = rule;
}

/// <summary>
/// The processor's answer for a file it refused, alone in its TAR: one of the <see cref="PackageRejections"/> codes, the rule
/// of the format and the place that it is about.
/// </summary>
public sealed partial record PackageRejection(string Code,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Rule = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Place = null)
{
    public const string FileName = "rejection.json";

    /// <summary>Where the TAR has the files of a work that wasn't refused.</summary>
    public const string Files = "files/";

    /// <summary>What to answer when a file was refused for this; null for any other error.</summary>
    public static PackageRejection? Of(Exception error) => error switch
    {
        PackageRejectedException refused => new(refused.Code, refused.Rule, refused.Place),
        AyrException refused => new(refused.Answer switch
        {
            AyrAnswer.Damaged => PackageRejections.Damaged,
            AyrAnswer.Version => PackageRejections.OtherFormat,
            AyrAnswer.Size => PackageRejections.TooLarge,
            _ => PackageRejections.Refused
        }, refused.Rule, refused.Where),
        _ => null
    };

    /// <summary>As the trusted side takes it: untrusted code wrote it, so only what has the form of an answer is kept.</summary>
    public PackageRejectedException Accept()
    {
        var code = PackageRejections.Accept(Code);
        return new(code, "The processor refused the file: " + code, Place, Rule is { } rule && RulePattern().IsMatch(rule) ? rule : null);
    }

    [GeneratedRegex(@"\A[A-Z]{2,5}-[0-9]{1,3}\z")]
    private static partial Regex RulePattern();
}

/// <summary>
/// The upload failure reasons that Studio explains (docs/contracts.md, "Upload failure reasons"). The processor reads
/// untrusted input, so it reports only one of these codes, never text of its own, and the trusted side accepts a code only
/// when it is in this list: anything else is <see cref="InvalidPackage"/>. A place in the file can come with it, which is
/// shown as such (<see cref="PackagePath.Shown"/>) and only to people who edit the title.
/// </summary>
public static class PackageRejections
{
    /// <summary>It breaks a rule of the format, so it isn't an <c>.ayr</c> file.</summary>
    public const string Refused = "package-refused";

    /// <summary>The content of a file isn't what the contents list says of it.</summary>
    public const string Damaged = "package-damaged";

    /// <summary>It follows another version of the format.</summary>
    public const string OtherFormat = "package-other-format";

    /// <summary>It is larger than what every reader opens (<see cref="AyrLimits"/>).</summary>
    public const string TooLarge = "package-too-large";

    /// <summary>A name that keys, passwords, databases, source maps or development folders have.</summary>
    public const string PrivateFile = "package-private-file";

    /// <summary>The upload names a title that belongs to another work's file, or the other way around (trusted side).</summary>
    public const string OtherWork = "package-other-work";

    /// <summary>The title was made from another one's project, and its versions come only from its draft (trusted side).</summary>
    public const string Remix = "package-remix";

    /// <summary>The title has this version, or had it, with something else in it (trusted side).</summary>
    public const string VersionExists = "package-version-exists";

    /// <summary>The processor's output didn't pass the trusted checks, or named no known reason.</summary>
    public const string InvalidPackage = "invalid-package";

    /// <summary>The check didn't finish (trusted side, not the processor's answer): uploading again usually works.</summary>
    public const string ProcessingFailed = "processing-failed";

    /// <summary>Keeping the result would pass the workspace's storage for releases and media (trusted side).</summary>
    public const string RetainedQuotaExceeded = "retained-quota-exceeded";

    /// <summary>The file would be a new title, and the plan has no room for one (trusted side).</summary>
    public const string TitleLimit = "title-limit";

    /// <summary>The workspace or the uploader could no longer publish when the upload was checked (trusted side).</summary>
    public const string PublishingEnded = "publishing-ended";

    /// <summary>The upload waited too long to be checked (trusted side).</summary>
    public const string UploadExpired = "upload-expired";

    /// <summary>The title was deleted, or a moderator hid it, while its upload waited (trusted side).</summary>
    public const string WorkRetired = "work-retired";

    /// <summary>The codes a processor may report, in the order the docs list them.</summary>
    public static IReadOnlyList<string> Codes { get; } = [Refused, Damaged, OtherFormat, TooLarge, PrivateFile];

    /// <summary>The code a processor reported, when it is a known one; otherwise <see cref="InvalidPackage"/>.</summary>
    public static string Accept(string? code) => code is not null && Codes.Contains(code) ? code : InvalidPackage;

    /// <summary>What is wrong and what to change. Studio and the command show it as it is.</summary>
    /// <param name="place">What it is about, when that is known.</param>
    /// <param name="rule">The rule of the format, for <see cref="Refused"/>.</param>
    public static string Explain(string code, string? place = null, string? rule = null) => code switch
    {
        Refused => $"The file breaks a rule of the Ayrport format{(rule is null ? "" : $" ({rule})")}{(place is null ? "" : $", at “{place}”")}. Check it with “ayrport check”, which says what to change.",
        Damaged => $"{Named(place)} isn't what the file says of it, so a part of it changed or got lost. Pack the work again and upload that.",
        OtherFormat => $"The file follows another version of the Ayrport format. Ayrport takes the versions that begin with {AyrFile.Format.Split('.')[0]}: pack it again with the current tools.",
        TooLarge => "The file is larger than 256 MiB, or has more than 512 MiB or 2,000 files once it is unpacked. Leave out what it doesn't load, and compress large audio and video.",
        PrivateFile => $"{Named(place)} has the name of a key, a password file, a database, a source map or a development folder. Players can get everything in the file, so leave it out. Rename it if the work needs it.",
        OtherWork => "The file has another id than this title. Upload it without choosing a title, or give it the id of this one.",
        Remix => "This title was made from somebody else's project, so its versions are made from its draft in Studio, not from another file.",
        VersionExists => $"This title has {(place is null ? "this version" : $"version {place}")} already, or had it before it was deleted, with something else in it. Give the file a higher version number.",
        ProcessingFailed => "Ayrport couldn't finish checking the file. This is usually temporary: upload it again in a few minutes.",
        RetainedQuotaExceeded => "The workspace's storage is full. Delete versions you no longer need, then upload again.",
        TitleLimit => "The file would be a new title, and the workspace has as many as its plan allows. Delete one you no longer need, then upload again.",
        PublishingEnded => "The workspace's plan ended or your role changed before the upload was checked, so it couldn't be saved. Once you can publish here, upload it again.",
        UploadExpired => "The upload waited too long to be checked. Upload it again.",
        WorkRetired => "This title was deleted or hidden, so it takes no new versions.",
        _ => "The file didn't pass Ayrport's checks. Check it with “ayrport check”, and upload it again."
    };

    private static string Named(string? place) => place is null ? "A file" : $"“{place}”";
}
