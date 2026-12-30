using System.Data;
using System.Security.Cryptography;
using System.Text;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using MediatR;

namespace Ayrport.Application.Works;

/// <summary>A validated edition, ready to become a release of its work.</summary>
public sealed record NewEdition(Guid ReleaseId, Guid GameId, string Json, long Bytes, string Sha256,
    DateTimeOffset CreatedAt, bool Active, string? Version = null);

public sealed record StoredEdition(Guid ReleaseId, string Json);

/// <summary>An edition's document with the title's details, for its editors to take along: no credentials, URLs or storage paths.</summary>
public sealed record EditionExport(string Kind, string Slug, string Title, string Description, Guid ReleaseId,
    DateTimeOffset CreatedAt, WorkMetadata Work, IReadOnlyList<string> Tags, string ContentNotes, NativeEdition Edition,
    string? RemixCredit = null);

/// <summary>The editions of poems, graphics and tracks, and the media an edition refers to.</summary>
public interface IEditionStore
{
    /// <summary>
    /// Holds the workspace's quota lock until the current transaction ends. The cleanup of unused tracks holds it too,
    /// so a track that an edition refers to can't disappear before the edition is saved.
    /// </summary>
    Task LockQuotaAsync(string workspaceId, CancellationToken ct = default);

    /// <summary>The work's ready images among these, with their descriptions.</summary>
    Task<IReadOnlyDictionary<Guid, NativeImage>> ImagesAsync(Guid gameId, IReadOnlyCollection<Guid> ids,
        CancellationToken ct = default);

    Task<(int DurationSeconds, int[] Waveform)?> TrackAsync(Guid gameId, Guid audioId, CancellationToken ct = default);

    Task<(int StartSeconds, int DurationSeconds)?> ClipAsync(Guid gameId, Guid audioId, Guid clipId,
        CancellationToken ct = default);

    /// <summary>Whether this many more bytes fit under the workspace's <c>retained_bytes_mb</c>.</summary>
    Task<bool> FitsAsync(string workspaceId, long bytes, int? limitMb, CancellationToken ct = default);

    /// <summary>Adds the edition to the current unit of work.</summary>
    void Add(NewEdition edition);

    /// <summary>
    /// The active edition, or the one named by <paramref name="releaseId"/>. Players only get the active edition of a
    /// published work; an editor's <paramref name="preview"/> can name any other.
    /// </summary>
    Task<StoredEdition?> FindAsync(Guid gameId, Guid? releaseId, bool preview, CancellationToken ct = default);

    Task<EditionExport?> ExportAsync(string workspaceId, Guid gameId, Guid releaseId, CancellationToken ct = default);
}

public enum EditionOutcome
{
    Ok, NotFound, PublisherOffline, Hidden, PublishedGameEditForbidden, Conflict, DraftConflict, Invalid, TooLarge, StorageFull
}

public sealed record EditionResult(EditionOutcome Outcome, Guid ReleaseId = default, string? Message = null)
{
    public static implicit operator EditionResult(EditionOutcome outcome) => new(outcome);
    public static EditionResult Invalid(string message) => new(EditionOutcome.Invalid, Message: message);
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/games/{gameId}/editions</c>: validates what an editor wrote and keeps it as a
/// release. It only adds to the title, so it needs no state token: while that isn't published it becomes the one that
/// goes live, as a build does, and otherwise it waits until an editor activates it.
/// </summary>
public sealed record CreateEditionCommand(string? Subject, string WorkspaceId, Guid GameId, EditionInput Input,
    bool DraftOnly = false, DraftedEdition? Drafted = null) : IRequest<EditionResult>
{
    public Guid? ExpectedDraft { get; init; }
    public long? ExpectedReleases { get; init; }
}

/// <summary>An edition from an assistant. Its ID is known before its files are checked.</summary>
public sealed record DraftedEdition(Guid ReleaseId, string? Version = null);

public sealed class CreateEditionCommandValidator : AbstractValidator<CreateEditionCommand>
{
    public CreateEditionCommandValidator() => RuleFor(x => x.Drafted).Must(drafted => ReleaseDetails.IsValidVersion(drafted?.Version))
        .WithMessage(UpdateReleaseDetailsCommandValidator.InvalidVersion);
}

public sealed class CreateEditionCommandHandler(IStudioGameStore games, IEditionStore editions, IGameReleaseStore releases,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, InstanceConfiguration instance,
    CatalogOptions catalog, IUnitOfWork unitOfWork, TimeProvider clock, IDraftStore drafts)
    : IRequestHandler<CreateEditionCommand, EditionResult>
{
    public async Task<EditionResult> Handle(CreateEditionCommand request, CancellationToken cancellationToken)
    {
        var (subject, workspaceId, gameId, input, draftOnly, drafted) = request;
        // Reject unauthorized callers before taking the workspace lock.
        var membership = subject is null ? null : await memberships.GetAsync(workspaceId, subject, cancellationToken);
        var limits = await entitlements.GetAsync(workspaceId, cancellationToken);
        switch (GameAccess.CanPublish(workspaceId, subject, membership, limits, clock.GetUtcNow()))
        {
            case AccessDecision.Allowed: break;
            case AccessDecision.PublisherOffline: return EditionOutcome.PublisherOffline;
            default: return EditionOutcome.NotFound;
        }

        await using var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await editions.LockQuotaAsync(workspaceId, cancellationToken);
        if (request.ExpectedReleases is { } revision)
        {
            if (!await drafts.LockAsync(workspaceId, gameId, cancellationToken)) return EditionOutcome.NotFound;
            if (!(await drafts.StateAsync(gameId, cancellationToken)).Matches(request.ExpectedDraft, revision))
                return EditionOutcome.DraftConflict;
            membership = subject is null ? null : await memberships.GetAsync(workspaceId, subject, cancellationToken);
            limits = await entitlements.GetAsync(workspaceId, cancellationToken);
            if (GameAccess.CanPublish(workspaceId, subject, membership, limits, clock.GetUtcNow()) != AccessDecision.Allowed)
                return EditionOutcome.NotFound;
        }
        var game = await games.FindAsync(gameId, edit: true, cancellationToken);
        if (game is null || game.WorkspaceId != workspaceId || !PublicationKinds.IsNative(game.Kind) ||
            !catalog.Enabled(game.Kind) ||
            game.Kind != PublicationKinds.Poem && !instance.Enabled("processing")) return EditionOutcome.NotFound;
        if (game.IsHidden) return EditionOutcome.Hidden;
        if (game.IsPublished && draftOnly) return EditionOutcome.PublishedGameEditForbidden;
        if (input.Validate(game.Kind) is { } error) return EditionResult.Invalid(error);

        var ready = input.MediaIds.Length == 0 ? new Dictionary<Guid, NativeImage>()
            : await editions.ImagesAsync(gameId, input.MediaIds, cancellationToken);
        if (input.MediaIds.Any(id => !ready.TryGetValue(id, out var image) || string.IsNullOrWhiteSpace(image.AltText)))
            return EditionResult.Invalid("Every graphic must be ready, belong to this work and have alternative text.");
        var track = input.AudioId is { } audioId
            ? await editions.TrackAsync(gameId, audioId, cancellationToken) : null;
        if (input.AudioId.HasValue && track is null)
            return EditionResult.Invalid("Choose a processed track from this work.");
        var clip = input.AudioId is { } source && input.ClipAudioId is { } clipId
            ? await editions.ClipAsync(gameId, source, clipId, cancellationToken) : null;
        if (input.ClipAudioId.HasValue && clip is null)
            return EditionResult.Invalid("Select a ready excerpt from this recording.");

        var document = NativeEdition.Create(input, input.MediaIds.Select(id => ready[id]).ToArray(), track, clip);
        var json = document.Serialize();
        var utf8 = Encoding.UTF8.GetBytes(json);
        if (limits?.Limit("upload_bytes_mb") is { } max && utf8.Length > max * 1024L * 1024L)
            return EditionOutcome.TooLarge;
        if (!await editions.FitsAsync(workspaceId, utf8.Length, limits?.Limit("retained_bytes_mb"), cancellationToken))
            return EditionOutcome.StorageFull;

        var now = clock.GetUtcNow();
        // People may have bought a paid title that was published once: they get only what a review approved.
        var activate = !game.IsPublished && !(game.CreatorSale && game.FirstPublishedAt is not null);
        var edition = new NewEdition(drafted?.ReleaseId ?? Guid.NewGuid(), gameId, json, utf8.Length,
            Convert.ToHexStringLower(SHA256.HashData(utf8)), now, activate,
            ReleaseDetails.Version(drafted?.Version));
        editions.Add(edition);
        if (activate)
        {
            if (game.ActiveReleaseId is { } previous) await releases.DeactivateAsync(previous, now, cancellationToken);
            game.ActiveReleaseId = edition.ReleaseId;
        }
        // The state token must change even when the clock hasn't moved. The row's version covers an edit, a deletion,
        // a moderator's decision or a changed asset since the token was checked.
        games.Touch(game, now > game.UpdatedAt.AddMicroseconds(1) ? now : game.UpdatedAt.AddMicroseconds(1));
        if (!(await unitOfWork.SaveAsync(SaveConflict.Concurrency, cancellationToken)).IsSaved)
            return EditionOutcome.Conflict;
        await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        return new EditionResult(EditionOutcome.Ok, edition.ReleaseId);
    }
}

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/games/{gameId}/editions/{releaseId}/export</c>: an editor's own edition as a
/// document, also after a withdrawal, a lapsed plan or an operator who turned the kind off. Null when not theirs.
/// </summary>
public sealed record ExportEditionQuery(string? Subject, string WorkspaceId, Guid GameId, Guid ReleaseId)
    : IRequest<EditionExport?>;

public sealed class ExportEditionQueryHandler(IEditionStore editions, IWorkspaceMemberships memberships)
    : IRequestHandler<ExportEditionQuery, EditionExport?>
{
    public async Task<EditionExport?> Handle(ExportEditionQuery request, CancellationToken cancellationToken) =>
        await StudioAccess.IsEditorAsync(memberships, request.WorkspaceId, request.Subject, cancellationToken)
            ? await editions.ExportAsync(request.WorkspaceId, request.GameId, request.ReleaseId, cancellationToken)
            : null;
}
