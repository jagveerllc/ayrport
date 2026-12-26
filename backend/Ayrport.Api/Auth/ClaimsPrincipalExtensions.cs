using System.Security.Claims;
using Ayrport.Application.Common;

namespace Ayrport.Api.Auth;

public static class ClaimsPrincipalExtensions
{
    /// <summary>The signed-in person's stable <c>sub</c>, or null when the request is anonymous.</summary>
    public static string? Subject(this ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true ? user.FindFirstValue("sub") : null;

    /// <summary>
    /// The person's <c>email</c>, lowercased, only when the identity provider says it is verified
    /// (<c>email_verified</c>, a boolean or the string "true"); otherwise null. An unverified address could belong to
    /// anyone, so it never matches an invitation or labels a share.
    /// </summary>
    public static string? VerifiedEmail(this ClaimsPrincipal user)
    {
        if (!string.Equals(user.FindFirstValue("email_verified"), "true", StringComparison.OrdinalIgnoreCase))
            return null;
        var email = user.FindFirstValue("email");
        return PersonText.IsEmail(email) ? PersonText.NormalizeEmail(email!) : null;
    }

    /// <summary>The signed-in person as the sharing handlers see them.</summary>
    public static CallerIdentity Caller(this ClaimsPrincipal user) =>
        new(user.Subject() ?? throw new InvalidOperationException("The request is not signed in."),
            PersonText.Label(user.FindFirstValue("name")), user.VerifiedEmail());
}
