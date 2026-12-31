using Ayrport.Application.GameServices;
using Ayrport.Application.Publishing;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// The one answer to each refusal of a studio request, on every route (docs/workspaces.md, "Problems"). A route never
/// maps an outcome itself, so the same refusal always has the same status and code.
/// </summary>
internal static class StudioProblems
{
    /// <summary>The value as JSON, or the refusal's problem.</summary>
    public static IResult Answer<T>(StudioResult<T> result) =>
        result.Outcome == StudioOutcome.Ok ? Results.Ok(result.Value) : For(result.Outcome);

    /// <summary>The refusal's sentence alone, for answers that aren't HTTP problems.</summary>
    public static string Detail(StudioOutcome outcome) => ApiProblems.Of(For(outcome)).Message;

    public static IResult For(StudioOutcome outcome) => outcome switch
    {
        StudioOutcome.Forbidden => ApiProblems.Problem(403, "publisher-role-required",
            "Only Owners, Admins and Members of this workspace can change this."),
        StudioOutcome.PublisherOffline =>
            ApiProblems.Problem(402, "publishing-plan-required", "This workspace needs a publishing plan to do this.",
                links: AccountPages.Upgrade),
        StudioOutcome.PublishedGameEditForbidden => ApiProblems.PublishedGameEditForbidden(),
        StudioOutcome.Hidden => ApiProblems.Problem(409, "title-hidden",
            "A moderator has hidden this title, so it can't change.", links: AccountPages.Decisions),
        StudioOutcome.Conflict => ApiProblems.Problem(409, "game-conflict",
            "This title changed in another session. Reload the page and try again."),
        StudioOutcome.InvalidWork => ApiProblems.Invalid("A title keeps its kind. " + WorkMetadata.Invalid),
        StudioOutcome.GeneralOnly => ApiProblems.Problem(409, "mature-not-allowed",
            "Only games and stories can have mature themes. A version says what it is in the categories of its ayrport-game.json."),
        StudioOutcome.TeamRequired =>
            ApiProblems.Problem(400, "team-required", "Only a Team's titles can be shared with a team."),
        StudioOutcome.AudienceRequired =>
            ApiProblems.Problem(400, "audience-required", "Choose who can play first: people, the team or everyone."),
        StudioOutcome.PublishedGameLimit =>
            ApiProblems.Problem(402, "published-game-limit",
                "This workspace has published as many titles as its plan allows.", links: AccountPages.Upgrade),
        StudioOutcome.PublicationConflict =>
            ApiProblems.Problem(409, "publication-conflict",
                "Another title was published at the same moment. Try again."),
        StudioOutcome.ReleaseRequired =>
            ApiProblems.Problem(409, "release-required", "Save or upload a version first."),
        StudioOutcome.ReleaseNotFound => ApiProblems.Problem(404, "release-not-found", "This version was deleted."),
        StudioOutcome.ActiveRelease => ApiProblems.Problem(409, "active-release",
            "This is the version in use. Choose another one before you delete it."),
        StudioOutcome.DraftConflict => ApiProblems.Problem(409, "draft-conflict",
            "The project or its versions changed. Compare changes before saving again."),
        StudioOutcome.TestExpired => ApiProblems.Problem(409, "test-expired",
            "The private preview is unavailable. Run Test again and check the version before saving."),
        StudioOutcome.StorageFull => ApiProblems.Problem(402, "storage-quota-exceeded",
            "The workspace storage limit has been reached."),
        StudioOutcome.DraftNeedsRelease => ApiProblems.Problem(409, "draft-needs-version",
            "The Studio draft still references this version. Save the project without that reference or discard the draft first."),
        StudioOutcome.BoardLimit => ApiProblems.Problem(409, "board-limit",
            $"This game has reached its {GameScores.MaxBoards}-board limit."),
        StudioOutcome.UploadsUnavailable =>
            ApiProblems.Problem(503, "uploads-unavailable", "Builds can't be uploaded right now. Try again later."),
        StudioOutcome.UploadsBusy =>
            ApiProblems.Problem(503, "uploads-busy", "Other uploads are being joined. Retry completion."),
        StudioOutcome.UploadInProgress => ApiProblems.Problem(409, "upload-in-progress",
            "A matching upload is being recorded. Retry completion."),
        StudioOutcome.InvalidUploadParts => ApiProblems.Invalid("A part is missing or expired, or the ZIP digest differs."),
        StudioOutcome.PartTypeRequired =>
            ApiProblems.Problem(415, "part-type-required", "Send each part as application/octet-stream."),
        StudioOutcome.PackageTooLarge =>
            ApiProblems.Problem(413, "upload-too-large", "The ZIP is larger than this workspace's upload limit."),
        StudioOutcome.ZipRequired => ApiProblems.Problem(415, "zip-required",
            "Choose a ZIP package exported for the browser."),
        StudioOutcome.EmptyPackage => ApiProblems.Problem(400, "empty-upload",
            "The ZIP is empty. Choose your exported game's ZIP."),
        _ => ApiProblems.NotFound()
    };
}
