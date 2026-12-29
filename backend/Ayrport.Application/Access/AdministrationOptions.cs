using Jagveer.Platform.Runtime.Accounts;
using Microsoft.Extensions.Options;

namespace Ayrport.Application.Access;

/// <summary>
/// Lets Administration choose the titles on the first page, and with JamsEnabled run the jams, instead of <see cref="OperatorOptions"/>.
/// It never opens hidden titles.
/// </summary>
public sealed class AdministrationOptions
{
    public const string SectionName = "Administration";
    public bool Enabled { get; set; }
    public bool JamsEnabled { get; set; }
    public string[] Subjects { get; set; } = [];
    public string SigningKey { get; set; } = "";
}

public interface IAdministrationDelegation
{
    bool Authorizes(string subject, string capability);
}

/// <summary>Request-scoped. Check the same local rights before every operation, including withdrawals and retries.</summary>
public sealed class AdministrationAccess(AdministrationOptions options, IDeletedAccounts deleted,
    IAdministrationDelegation delegation, IPlayerAdmission? admission = null)
{
    private string? admitted;

    public async Task<bool> AdmitsAsync(string? subject, string capability, CancellationToken ct)
    {
        if (!options.Enabled || string.IsNullOrWhiteSpace(subject) ||
            !delegation.Authorizes(subject, capability)) return false;
        if (subject == admitted) return true;
        if (!options.Subjects.Contains(subject, StringComparer.Ordinal) ||
            await deleted.ContainsAsync(subject, ct) ||
            admission != null && !await admission.AdmittedAsync(subject, ct)) return false;
        admitted = subject;
        return true;
    }
}

public sealed class AdministrationOptionsValidator : IValidateOptions<AdministrationOptions>
{
    public ValidateOptionsResult Validate(string? name, AdministrationOptions options)
    {
        if (!options.Enabled) return options.JamsEnabled
            ? ValidateOptionsResult.Fail("Administration:JamsEnabled requires Administration:Enabled.")
            : ValidateOptionsResult.Success;
        if (options.Subjects is not { Length: > 0 } || options.Subjects.Any(s =>
                string.IsNullOrWhiteSpace(s) || s.Trim() != s || s.Length > 256 || s.Any(char.IsControl)) ||
            options.Subjects.Distinct(StringComparer.Ordinal).Count() != options.Subjects.Length)
            return ValidateOptionsResult.Fail("Administration:Subjects must contain distinct, exact Accounts subject IDs.");
        try
        {
            if (!string.IsNullOrEmpty(options.SigningKey) && Convert.FromBase64String(options.SigningKey).Length >= 32)
                return ValidateOptionsResult.Success;
        }
        catch (FormatException) { }
        return ValidateOptionsResult.Fail("Administration:SigningKey must encode at least 32 random bytes in base64.");
    }
}
