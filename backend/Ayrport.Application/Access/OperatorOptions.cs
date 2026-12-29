using Microsoft.Extensions.Options;

namespace Ayrport.Application.Access;

/// <summary>
/// The <c>Operator</c> section: who chooses the titles on the first page, runs game jams, and may open a title that a moderator hid
/// or that is for sale, to judge an appeal or review an offer. Reports and decisions themselves are in Accounts.
/// </summary>
public sealed class OperatorOptions
{
    public const string SectionName = "Operator";

    public string[] Subjects { get; set; } = [];

    public bool IsOperator(string? subject) =>
        subject is not null && Subjects.Contains(subject, StringComparer.Ordinal);
}

/// <summary>
/// Fails startup on a subject that could never match a signed-in person: blank, padded, over 256 characters or with
/// control characters. Subjects are compared exactly.
/// </summary>
public sealed class OperatorOptionsValidator : IValidateOptions<OperatorOptions>
{
    public ValidateOptionsResult Validate(string? name, OperatorOptions options)
    {
        var failures = (options.Subjects ?? [])
            .Select((subject, index) => (subject, index))
            .Where(x => string.IsNullOrWhiteSpace(x.subject) || x.subject.Trim() != x.subject ||
                        x.subject.Length > 256 || x.subject.Any(char.IsControl))
            .Select(x => $"Operator:Subjects:{x.index} must be a person's ID exactly as Accounts has it.")
            .ToList();
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
