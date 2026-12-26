using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Domain.Access;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Publishing;

/// <summary>
/// A plain-text version label and notes for the release. A label is one line and notes keep their line breaks.
/// Both may be absent.
/// </summary>
public static class ReleaseDetails
{
    public const int MaxVersion = 40;
    public const int MaxNotes = 2000;

    /// <summary>The label to store: trimmed, null when blank.</summary>
    public static string? Version(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>The notes to store: line breaks as <c>\n</c>, trimmed, null when blank.</summary>
    public static string? Notes(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    /// <summary>Null (none), or a label of at most <see cref="MaxVersion"/> characters on one line.</summary>
    public static bool IsValidVersion(string? value) =>
        Version(value) is not { } version || (version.Length <= MaxVersion && IsText(version, lineBreaks: false));

    /// <summary>Null (none), or notes of at most <see cref="MaxNotes"/> characters.</summary>
    public static bool IsValidNotes(string? value) =>
        Notes(value) is not { } notes || (notes.Length <= MaxNotes && IsText(notes, lineBreaks: true));

    /// <summary>
    /// No control characters but line breaks and tabs (where allowed), no line or paragraph separators, no
    /// bidirectional overrides (which make text read differently from what it says), and no unpaired surrogates.
    /// </summary>
    private static bool IsText(string value, bool lineBreaks)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                continue;
            }
            if (char.IsSurrogate(c) || c is '\u2028' or '\u2029' or (>= '\u202a' and <= '\u202e') or
                    (>= '\u2066' and <= '\u2069'))
                return false;
            if (char.IsControl(c) && !(lineBreaks && c is '\n' or '\t'))
                return false;
        }
        return true;
    }
}

/// <summary>
/// <c>PATCH /api/workspaces/{workspaceId}/games/{gameId}/releases/{releaseId}</c>: an editor of a workspace that may
/// publish sets a validated release's version label or notes (null leaves a field unchanged and empty clears it).
/// Changes to the active release are immediately visible. The releases of a title that a moderator hid don't change.
/// </summary>
public sealed record UpdateReleaseDetailsCommand(string? Subject, string WorkspaceId, Guid GameId, Guid ReleaseId,
    string? Version, string? Notes,
    GameExpectation? Expected = null, bool DraftOnly = false, string? StateToken = null)
    : IRequest<StudioResult<GameReleaseView>>;

public sealed class UpdateReleaseDetailsCommandValidator : AbstractValidator<UpdateReleaseDetailsCommand>
{
    public UpdateReleaseDetailsCommandValidator()
    {
        ClassLevelCascadeMode = CascadeMode.Stop;
        RuleFor(x => x).Must(x => x.Version is not null || x.Notes is not null)
            .WithMessage("Send a version or notes.");
        RuleFor(x => x.Version).Must(ReleaseDetails.IsValidVersion)
            .WithMessage(InvalidVersion);
        RuleFor(x => x.Notes).Must(ReleaseDetails.IsValidNotes)
            .WithMessage(InvalidNotes);
    }

    public const string InvalidVersion = "A version is one line of at most 40 characters.";
    public const string InvalidNotes = "Release notes are plain text of at most 2000 characters.";
}

public sealed class UpdateReleaseDetailsCommandHandler(
    IStudioGameStore store, IGameReleaseStore releases, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IUnitOfWork unitOfWork, TimeProvider clock, StoryOptions? stories = null)
    : IRequestHandler<UpdateReleaseDetailsCommand, StudioResult<GameReleaseView>>
{
    public async Task<StudioResult<GameReleaseView>> Handle(UpdateReleaseDetailsCommand request,
        CancellationToken cancellationToken)
    {
        var game = await store.FindAsync(request.GameId, edit: true, cancellationToken);
        if (game is null || game.WorkspaceId != request.WorkspaceId ||
            game.Kind == PublicationKinds.Story && stories?.Uploads != true)
            return StudioOutcome.NotFound;
        if (request.Expected is { } expected && !expected.Matches(game))
            return StudioOutcome.Conflict;
        var decision = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, game.WorkspaceId,
            request.Subject, cancellationToken);
        if (decision != AccessDecision.Allowed)
            return StudioAccess.Refusal(decision);
        if (request.StateToken is { } token && token != GameExpectation.From(game).Token(game.Id))
            return StudioOutcome.Conflict;
        if (request.DraftOnly && game.IsPublished && game.ActiveReleaseId == request.ReleaseId)
            return StudioOutcome.PublishedGameEditForbidden;
        if (game.IsHidden)
            return StudioOutcome.Hidden;
        var release = await releases.FindReleaseAsync(request.GameId, request.ReleaseId, validatedOnly: true,
            edit: true, cancellationToken);
        if (release is null)
            return StudioOutcome.ReleaseNotFound;

        var version = request.Version is null ? release.Version : ReleaseDetails.Version(request.Version);
        var notes = request.Notes is null ? release.Notes : ReleaseDetails.Notes(request.Notes);
        if (version != release.Version || notes != release.Notes)
        {
            release.Version = version;
            release.Notes = notes;
            store.Touch(game, clock.GetUtcNow());
            if (!(await unitOfWork.SaveAsync(SaveConflict.Concurrency, cancellationToken)).IsSaved)
                return StudioOutcome.Conflict;
        }
        return StudioResult<GameReleaseView>.Ok(
            (await ReleaseViews.ListAsync([release], releases, cancellationToken))[0]);
    }
}
