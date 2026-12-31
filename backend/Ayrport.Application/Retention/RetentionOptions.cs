using Microsoft.Extensions.Options;

namespace Ayrport.Application.Retention;

/// <summary>What the retention policy can remove, each with its own period.</summary>
public enum RetentionCategory
{
    /// <summary>The builds of works whose workspace's publishing right has ended.</summary>
    LapsedPublishing,

    /// <summary>The builds of works a moderator hid.</summary>
    HiddenWorks,

    /// <summary>Validated releases that aren't a work's active one.</summary>
    InactiveReleases,

    /// <summary>Package and image uploads that never finished processing.</summary>
    OrphanedUploads
}

/// <summary>
/// The <c>Retention</c> section: how long Ayrport keeps builds and uploads nobody can use. Every period is in
/// days and null by default, which keeps everything: nothing is deleted automatically unless an operator sets a period.
/// A period counts from the later of when the item entered its state and when the period was first set, so turning a
/// policy on, or shortening it, never removes anything without the full period's notice in the studio.
/// </summary>
public sealed class RetentionOptions
{
    public const string SectionName = "Retention";
    public const int MaxDays = 3650;

    public int? LapsedPublishingDays { get; set; }
    public int? HiddenWorksDays { get; set; }
    public int? InactiveReleasesDays { get; set; }
    public int? OrphanedUploadsDays { get; set; }

    public int? Days(RetentionCategory category) => category switch
    {
        RetentionCategory.LapsedPublishing => LapsedPublishingDays,
        RetentionCategory.HiddenWorks => HiddenWorksDays,
        RetentionCategory.InactiveReleases => InactiveReleasesDays,
        RetentionCategory.OrphanedUploads => OrphanedUploadsDays,
        _ => null
    };

    public static string Key(RetentionCategory category) => $"{SectionName}:{category}Days";
}

public sealed class RetentionOptionsValidator : IValidateOptions<RetentionOptions>
{
    public ValidateOptionsResult Validate(string? name, RetentionOptions options)
    {
        var failures = Enum.GetValues<RetentionCategory>()
            .Where(category => options.Days(category) is < 1 or > RetentionOptions.MaxDays)
            .Select(category =>
                $"{RetentionOptions.Key(category)} must be empty (keep) or 1 to {RetentionOptions.MaxDays} days.")
            .ToList();
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>When something in a retention state is removed.</summary>
public static class RetentionSchedule
{
    /// <summary>
    /// A full period after the later of <paramref name="since"/> (when it entered its state) and
    /// <paramref name="policySince"/> (when the period was first set; null when nothing has recorded that yet, which
    /// happens no earlier than <paramref name="now"/>).
    /// </summary>
    public static DateTimeOffset RemoveAt(DateTimeOffset since, DateTimeOffset? policySince, int days,
        DateTimeOffset now)
    {
        var effective = policySince ?? now;
        return (since > effective ? since : effective).AddDays(days);
    }
}
