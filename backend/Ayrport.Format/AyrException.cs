namespace Ayrport.Format;

/// <summary>Why a file isn't opened, in the words of the format's test collection.</summary>
public enum AyrAnswer
{
    /// <summary>The file breaks a rule that is checked before anything of it is used (ZIP-19).</summary>
    Refuse,

    /// <summary>The content of an entry isn't what the file says of it (ZIP-20).</summary>
    Damaged,

    /// <summary>The file follows another version of the format (VER-2).</summary>
    Version,

    /// <summary>The file is larger than <see cref="AyrLimits"/>. That doesn't make it wrong (ZIP-17).</summary>
    Size,
}

/// <summary>A file that isn't opened, or an entry that isn't passed on.</summary>
/// <param name="answer">What to say of the file.</param>
/// <param name="rule">The number of the rule in the specification, such as <c>ZIP-6</c>.</param>
/// <param name="message">What is wrong, in one sentence without any text of the file.</param>
/// <param name="where">
/// The name of the entry, or the place in the contents list such as <c>/previews/0/title</c>. The file's maker wrote
/// it, so it is untrusted text.
/// </param>
public sealed class AyrException(AyrAnswer answer, string rule, string message, string? where = null)
    : Exception(message)
{
    public AyrAnswer Answer { get; } = answer;
    public string Rule { get; } = rule;
    public string? Where { get; } = where;

    internal static AyrException Refuse(string rule, string message, string? where = null) =>
        new(AyrAnswer.Refuse, rule, message, where);
}
