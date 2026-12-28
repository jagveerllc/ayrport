using Ayrport.Api.Auth;
using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Downloads;
using Jagveer.Platform.Runtime.Problems;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// Refusals an endpoint answers. Each has a stable code, listed in docs, and a sentence for the person that the app shows
/// as it is.
/// </summary>
public static class ApiProblems
{
    /// <param name="links">Pages of the account center where this can be changed: names from <see cref="AccountPages"/>.</param>
    public static IResult Problem(int status, string code, string detail,
        IReadOnlyDictionary<string, object?>? extensions = null, params string[] links) =>
        new Refusal(new ProblemException(code, status, ProblemCodes.Title(status), detail)
        {
            Extensions = extensions ?? new Dictionary<string, object?>(), LinkKeys = links
        });

    /// <summary>402 with the way to buy it, or 404 when it isn't for sale after all.</summary>
    /// <exception cref="PurchaseRequiredException">402</exception>
    public static async Task<IResult> PurchaseRequiredAsync(HttpContext http, Guid publicationId, CancellationToken ct)
    {
        await http.RequestServices.GetRequiredService<Purchases>()
            .RequireAsync(publicationId.ToString(), http.User.Subject(), ct);
        return NotFound();
    }

    /// <summary>The request itself is wrong: 400 <c>invalid-request</c>, with a sentence that says how.</summary>
    public static IResult Invalid(string detail) => Problem(400, "invalid-request", detail);

    /// <summary>The same words whether it never existed or this person may not know about it.</summary>
    public static IResult NotFound() =>
        Problem(404, "not-found", "This wasn't found. It may have been removed, or you may not have access to it.");

    /// <summary>Why this person can't open a title: paused, once public and offline now, or simply not found.</summary>
    public static IResult Unavailable(AccessDecision decision) => decision switch
    {
        AccessDecision.DownloadLimit => DownloadLimitReached(),
        AccessDecision.TitleOffline =>
            Problem(404, "title-offline", "This title is offline. Its publisher may bring it back."),
        _ => NotFound()
    };

    public static IResult SignInRequired() => Problem(401, "sign-in-required", "Sign in first.");

    public static IResult DownloadLimitReached() => Problem(429, "download-limit",
        "This title was played or opened as often as its workspace's plan includes in a month. It is back on the 1st.");

    /// <summary>One visitor's share of a workspace's downloads is used up (<see cref="VisitorShares"/>).</summary>
    public static IResult VisitorDownloadLimitReached(string? subject) => Problem(429, "visitor-download-limit",
        subject is null
            ? "This connection has downloaded as much of this publisher's titles as one visitor can for now. Sign in to go on, or come back later."
            : "You have downloaded as much of this publisher's titles as one person can for now. Come back later.");

    public static IResult NoRoom(DownloadRoom room, string? subject) =>
        room == DownloadRoom.VisitorSpent ? VisitorDownloadLimitReached(subject) : DownloadLimitReached();

    public static IResult PublishedGameEditForbidden() => Problem(403, "insufficient-scope",
        "Changing a published title needs a key or connection that may write and publish.");

    /// <summary>The refusal as an exception, for code that answers no request itself.</summary>
    internal static ProblemException Of(IResult refusal) => ((Refusal)refusal).Problem;

    /// <summary>Written when it is sent, because its links depend on the deployment.</summary>
    internal sealed class Refusal(ProblemException problem) : IResult
    {
        public ProblemException Problem { get; } = problem;

        public Task ExecuteAsync(HttpContext httpContext) =>
            Problem.ToResult(httpContext.RequestServices.GetService<AccountLinks>()).ExecuteAsync(httpContext);
    }
}
