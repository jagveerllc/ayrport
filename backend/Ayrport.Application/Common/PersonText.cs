using System.ComponentModel.DataAnnotations;

namespace Ayrport.Application.Common;

/// <summary>
/// The signed-in person as invitations see them. <see cref="Name"/> and <see cref="VerifiedEmail"/> come from the
/// token's claims; the email only when the identity provider says it is verified (<c>email_verified</c>), and
/// lowercased. They label an invitation and match its address; they never grant anything else.
/// </summary>
public sealed record CallerIdentity(string Subject, string? Name, string? VerifiedEmail);

/// <summary>Rules for names and email addresses that people and tokens bring.</summary>
public static class PersonText
{
    public const int MaxName = 200;
    public const int MaxEmail = 254;
    public const int MaxSubject = 256;

    public static bool IsName(string? value) =>
        value?.Trim() is { Length: >= 1 and <= MaxName } name && !name.Any(char.IsControl);

    public static bool IsEmail(string? value) =>
        value?.Trim() is { Length: > 0 and <= MaxEmail } email && new EmailAddressAttribute().IsValid(email);

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    /// <summary>A display label from a claim: trimmed and cut to 200 characters; null when empty or unsafe.</summary>
    public static string? Label(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Any(char.IsControl))
            return null;
        return text.Length <= MaxName ? text : text[..MaxName].TrimEnd();
    }
}
