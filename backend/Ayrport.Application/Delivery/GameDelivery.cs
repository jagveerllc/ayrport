using System.Security.Cryptography;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.GameServices;
using Ayrport.Application.Plays;
using Ayrport.Application.Publishing;
using FluentValidation;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Application.Delivery;

/// <summary>Game delivery as this deployment configures it (<c>GameDelivery:*</c>, <c>Storage:Mode</c>).</summary>
public interface IGameDeliveryConfig
{
    /// <summary>Launches are allowed (<c>GameDelivery:Enabled</c>).</summary>
    bool Enabled { get; }

    /// <summary>Release files can be served: storage is local or a bucket.</summary>
    bool CanServeFiles { get; }

    /// <summary>The release's file is in storage now. A bucket is trusted to have what a release lists.</summary>
    bool HasFile(Guid releaseId, string path);

    bool HasTrack(Guid audioId);
    bool HasGraphic(Guid mediaId, bool svg);
}

/// <summary>
/// Whether a file may be sent. <see cref="MonthSpent"/>: the workspace's titles have reached what its plan includes.
/// <see cref="VisitorSpent"/>: this visitor has had their share of that.
/// </summary>
public enum DownloadRoom { Counted, MonthSpent, VisitorSpent }

/// <summary>Counts what is downloaded of a workspace's titles in a month, against <c>monthly_delivery_mb</c>.</summary>
public interface IDeliveryMeter
{
    /// <summary>
    /// Counts <paramref name="bytes"/> right before they are sent to <paramref name="subject"/>, unless there is no room for
    /// them. The workspace's own members have twice as much of the month as others, and no share of their own.
    /// </summary>
    Task<DownloadRoom> CountAsync(string workspaceId, int? limitMb, string? subject, long bytes, CancellationToken ct = default);

    /// <summary>False when this visitor's share is used up, so that nothing opens which can't load.</summary>
    Task<bool> MayStartAsync(string workspaceId, int? limitMb, string? subject, CancellationToken ct = default);
}

/// <summary>
/// A launch as its ticket or session finds it; a session's also says when it was redeemed and when it expires.
/// </summary>
public sealed record LaunchRow(Guid Id, Guid GameId, Guid ReleaseId, string? Subject, bool Preview,
    DateTimeOffset? RedeemedAt = null, DateTimeOffset? SessionExpiresAt = null,
    string? ApprovedNotice = null, Guid? ContinueRevisionId = null);

public sealed record NewLaunch(Guid Id, Guid GameId, Guid ReleaseId, string? Subject, bool Preview,
    string TicketHash, DateTimeOffset TicketExpiresAt, string? ApprovedNotice = null, Guid? ContinueRevisionId = null);

/// <summary>A file of a release, as its inventory lists it, with the size of its Brotli copy when it has one.</summary>
public sealed record ReleaseFile(long Bytes, string Sha256, long? BrotliBytes = null);

public interface ILaunchStore
{
    /// <summary>Adds the launch, written by <see cref="IUnitOfWork.SaveAsync"/>.</summary>
    void Add(NewLaunch launch);

    /// <summary>The launch whose unredeemed ticket this is, unexpired at <paramref name="now"/>.</summary>
    Task<LaunchRow?> FindByTicketAsync(Guid launchId, string ticketHash, DateTimeOffset now,
        CancellationToken ct = default);

    /// <summary>
    /// Redeems the ticket for a session, once: true only for the request that did, while the ticket was unredeemed
    /// and unexpired at <paramref name="now"/>.
    /// </summary>
    Task<bool> RedeemAsync(Guid launchId, string sessionHash, DateTimeOffset now, DateTimeOffset sessionExpiresAt,
        CancellationToken ct = default);

    /// <summary>The launch this session belongs to, unexpired at <paramref name="now"/>.</summary>
    Task<LaunchRow?> FindBySessionAsync(Guid launchId, string sessionHash, DateTimeOffset now,
        CancellationToken ct = default);

    /// <summary>
    /// Moves the redeemed session's expiry later, to <paramref name="expiresAt"/>, while it hasn't expired at
    /// <paramref name="now"/>; never earlier. True when it moved.
    /// </summary>
    Task<bool> RenewSessionAsync(Guid launchId, DateTimeOffset now, DateTimeOffset expiresAt,
        CancellationToken ct = default);

    /// <summary>
    /// The file in the inventory of the game's release, while that release is validated (not deleted by its
    /// publisher or the retention policy); null otherwise.
    /// </summary>
    Task<ReleaseFile?> FindFileAsync(Guid gameId, Guid releaseId, string path, CancellationToken ct = default);
}

/// <summary>Launch tickets, bridge nonces and session tokens: 256 random bits, base64url; only hashes are stored.</summary>
public static class LaunchTokens
{
    public static readonly TimeSpan TicketLifetime = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan PlaySession = TimeSpan.FromHours(2);

    /// <summary>A player's session is renewed by a file request in its last hour...</summary>
    public static readonly TimeSpan RenewalWindow = TimeSpan.FromHours(1);

    /// <summary>...for another <see cref="PlaySession"/>, up to this long after it was redeemed.</summary>
    public static readonly TimeSpan MaxPlaySession = TimeSpan.FromHours(12);

    /// <summary>
    /// The later expiry a player's session gets from a request at <paramref name="now"/>: only in its last
    /// <see cref="RenewalWindow"/>, and never past <see cref="MaxPlaySession"/> from its redemption.
    /// </summary>
    public static DateTimeOffset? Renewal(LaunchRow launch, DateTimeOffset now)
    {
        if (launch.RedeemedAt is not { } redeemed ||
            launch.SessionExpiresAt is not { } expires || expires <= now || expires - now > RenewalWindow)
            return null;
        var renewed = now.Add(PlaySession);
        var cap = redeemed.Add(MaxPlaySession);
        if (renewed > cap)
            renewed = cap;
        return renewed > expires ? renewed : null;
    }

    public static string Create() => SecretTokens.Create("");

    public static string Hash(string token) => SecretTokens.Hash(token);

    /// <summary>A ticket or session token as sent: 32 to 128 characters.</summary>
    public static bool IsWellFormed(string? token) => token is { Length: >= 32 and <= 128 };
}

public enum DeliveryOutcome
{
    Ok, NotFound, Unavailable, DownloadLimit, VisitorDownloadLimit, PurchaseRequired, LaunchExpired, ReleaseChanged, FileUnavailable
}

public sealed record DeliveryResult<T>(DeliveryOutcome Outcome, T? Value = default)
{
    public string? PurchaseUrl { get; init; }

    public static DeliveryResult<T> Ok(T value) => new(DeliveryOutcome.Ok, value);

    public static implicit operator DeliveryResult<T>(DeliveryOutcome outcome) => new(outcome);
}

/// <summary>A new launch: its id (the origin's label), its ticket and the bridge's nonce, and whether it can save.</summary>
public sealed record IssuedLaunch(Guid LaunchId, string Ticket, string BridgeNonce, DateTimeOffset ExpiresAt,
    bool CanSave);

/// <summary>
/// <c>POST /api/games/{gameId}/launch</c>: a player's launch of the active release, or with <see cref="Preview"/> an
/// editor's private preview, of the active release or of the validated release <see cref="ReleaseId"/> names (to try
/// an update before activating it). A release is chosen only for a preview.
/// </summary>
public sealed record LaunchGameCommand(string? Subject, Guid GameId, bool Preview, Guid? ReleaseId = null,
    bool Story = false, Guid? ExcerptId = null, Guid? RevisionId = null, string? KeyWorkspace = null)
    : IRequest<DeliveryResult<IssuedLaunch>>;

public sealed class LaunchGameCommandHandler(
    IGameDeliveryConfig delivery, GameReadService access, IStudioGameStore games, IGameReleaseStore releases,
    ILaunchStore launches, IUnitOfWork unitOfWork, IDeliveryMeter meter, TimeProvider clock,
    IGameletLaunchStore? samples = null)
    : IRequestHandler<LaunchGameCommand, DeliveryResult<IssuedLaunch>>
{
    public async Task<DeliveryResult<IssuedLaunch>> Handle(LaunchGameCommand request,
        CancellationToken cancellationToken)
    {
        if (!delivery.Enabled)
            return DeliveryOutcome.Unavailable;
        if (request.ReleaseId is not null && !request.Preview ||
            request.ExcerptId.HasValue != request.RevisionId.HasValue ||
            request.ExcerptId != null && !request.Story && request.Preview ||
            request.KeyWorkspace != null && (!request.Story || !request.Preview))
            return DeliveryOutcome.NotFound;
        var read = await access.ReadToPlayAsync(request.GameId, request.Subject, request.Preview, cancellationToken,
            offer: OfferWanted.Sale);
        if (read.Unbought?.Kind == (request.Story ? "story" : "game"))
        {
            if (read.Unbought.Binding?.Sale == true &&
                !await meter.MayStartAsync(read.Unbought.Access.WorkspaceId, read.Entitlement?.DeliveryLimitMb,
                    request.Subject, cancellationToken))
                return DeliveryOutcome.VisitorDownloadLimit;
            return new DeliveryResult<IssuedLaunch>(DeliveryOutcome.PurchaseRequired)
                { PurchaseUrl = read.Unbought.Purchase?.Url };
        }
        if (read.Game is null)
            return read.Decision == AccessDecision.DownloadLimit
                ? DeliveryOutcome.DownloadLimit
                : DeliveryOutcome.NotFound;
        if (read.Game.Kind != (request.Story ? "story" : "game") ||
            request.KeyWorkspace != null && request.KeyWorkspace != read.Game.Access.WorkspaceId)
            return DeliveryOutcome.NotFound;
        if (!await meter.MayStartAsync(read.Game.Access.WorkspaceId, read.Entitlement?.DeliveryLimitMb, request.Subject, cancellationToken))
            return DeliveryOutcome.VisitorDownloadLimit;
        Guid releaseId;
        if (request.ReleaseId is { } chosen)
        {
            // The editors' preview of another release: any validated one of this game, active or not.
            if (await releases.FindReleaseAsync(request.GameId, chosen, validatedOnly: true, edit: false,
                    cancellationToken) is null)
                return DeliveryOutcome.NotFound;
            releaseId = chosen;
        }
        else
        {
            var game = await games.FindAsync(request.GameId, edit: false, cancellationToken);
            if (game?.ActiveReleaseId is not { } active)
                return DeliveryOutcome.NotFound;
            releaseId = active;
        }
        if (request.RevisionId is { } revision && (samples == null ||
            await samples.ContinuationAsync(request.GameId, releaseId, request.ExcerptId, revision,
                request.Preview, cancellationToken) == null))
            return DeliveryOutcome.NotFound;
        var ticket = LaunchTokens.Create();
        var bridgeNonce = LaunchTokens.Create();
        var expiresAt = clock.GetUtcNow().Add(LaunchTokens.TicketLifetime);
        var launchId = Guid.NewGuid();
        launches.Add(new NewLaunch(launchId, request.GameId, releaseId, request.Subject, request.Preview,
            LaunchTokens.Hash(ticket), expiresAt, read.Game.Rating.NoticeVersion(), request.RevisionId));
        await unitOfWork.SaveAsync(SaveConflict.None, cancellationToken);
        return DeliveryResult<IssuedLaunch>.Ok(new IssuedLaunch(launchId, ticket, bridgeNonce, expiresAt,
            request.Subject is not null && !(request.Story && request.Preview)));
    }
}

/// <summary>A ticket found for its launch, as of <see cref="CheckedAt"/>.</summary>
public sealed record LaunchTicket(LaunchRow Launch, DateTimeOffset CheckedAt);

/// <summary>
/// The first step of <c>POST /__session</c> on a launch's own origin (<see cref="LaunchId"/>, null on any other
/// host): the unredeemed, unexpired launch the ticket belongs to. The endpoint then counts the redemption against the
/// launch's player before <see cref="RedeemLaunchCommand"/> checks access and spends the ticket.
/// </summary>
public sealed record FindLaunchTicketQuery(Guid? LaunchId, string? Ticket) : IRequest<DeliveryResult<LaunchTicket>>;

public sealed class FindLaunchTicketQueryValidator : AbstractValidator<FindLaunchTicketQuery>
{
    public FindLaunchTicketQueryValidator() =>
        // Another host has no session route at all, whatever it is sent.
        RuleFor(x => x.Ticket).Must(LaunchTokens.IsWellFormed).When(x => x.LaunchId is not null)
            .WithMessage("This launch link isn't valid. Start the game again.");
}

public sealed class FindLaunchTicketQueryHandler(ILaunchStore launches, TimeProvider clock)
    : IRequestHandler<FindLaunchTicketQuery, DeliveryResult<LaunchTicket>>
{
    public async Task<DeliveryResult<LaunchTicket>> Handle(FindLaunchTicketQuery request,
        CancellationToken cancellationToken)
    {
        if (request.LaunchId is not { } launchId)
            return DeliveryOutcome.NotFound;
        var now = clock.GetUtcNow();
        var launch = await launches.FindByTicketAsync(launchId, LaunchTokens.Hash(request.Ticket!), now,
            cancellationToken);
        return launch is null
            ? DeliveryOutcome.LaunchExpired
            : DeliveryResult<LaunchTicket>.Ok(new LaunchTicket(launch, now));
    }
}

/// <summary>A redeemed launch's session token, for the game's own origin until <see cref="ExpiresAt"/>.</summary>
public sealed record GameSession(string Token, DateTimeOffset ExpiresAt, string? ContinueSlug = null,
    bool Story = false);

/// <summary>
/// Exchanges a single-use ticket for a two-hour session after rechecking access. A player needs the same
/// active release. An editor can preview any release of this game that is still validated.
/// A player's redeemed launch (not a preview) counts as a play (<see cref="IPlayRecorder"/>).
/// </summary>
public sealed record RedeemLaunchCommand(LaunchTicket Ticket) : IRequest<DeliveryResult<GameSession>>;

public sealed class RedeemLaunchCommandHandler(
    GameReadService access, IStudioGameStore games, IGameReleaseStore releases, ILaunchStore launches,
    IPlayRecorder plays, IGameletLaunchStore? samples = null)
    : IRequestHandler<RedeemLaunchCommand, DeliveryResult<GameSession>>
{
    public async Task<DeliveryResult<GameSession>> Handle(RedeemLaunchCommand request,
        CancellationToken cancellationToken)
    {
        var (launch, now) = (request.Ticket.Launch, request.Ticket.CheckedAt);
        var read = await access.ReadAsync(launch.GameId, launch.Subject, launch.Preview, cancellationToken,
            approvedNotice: launch.ApprovedNotice);
        if (read.Game is null)
            return DeliveryOutcome.NotFound;
        if (launch.Preview)
        {
            if (await releases.FindReleaseAsync(launch.GameId, launch.ReleaseId, validatedOnly: true, edit: false,
                    cancellationToken) is null)
                return DeliveryOutcome.ReleaseChanged;
        }
        else
        {
            var game = await games.FindAsync(launch.GameId, edit: false, cancellationToken);
            if (game?.ActiveReleaseId != launch.ReleaseId)
                return DeliveryOutcome.ReleaseChanged;
        }
        string? slug = null;
        if (launch.ContinueRevisionId is { } revision)
        {
            if (samples == null || read.Game.Kind is not ("game" or "story"))
                return DeliveryOutcome.NotFound;
            slug = await samples.ContinuationAsync(launch.GameId, launch.ReleaseId, null, revision,
                launch.Preview, cancellationToken);
            if (slug == null) return DeliveryOutcome.NotFound;
        }
        var session = LaunchTokens.Create();
        var expiresAt = now.Add(LaunchTokens.PlaySession);
        if (!await launches.RedeemAsync(launch.Id, LaunchTokens.Hash(session), now, expiresAt, cancellationToken))
            return DeliveryOutcome.LaunchExpired;
        if (!launch.Preview)
            await plays.RecordAsync(new StartedPlay(launch.Id, launch.GameId, launch.ReleaseId, launch.Subject, now),
                cancellationToken);
        return DeliveryResult<GameSession>.Ok(new GameSession(session, expiresAt, slug, read.Game.Kind == "story"));
    }
}

/// <summary>
/// A file the session may get: the release's inventory entry (with its Brotli copy's size, when it has one), and
/// its workspace's monthly download limit.
/// </summary>
public sealed record GameFileGrant(Guid ReleaseId, string Path, long Bytes, string Sha256, string WorkspaceId,
    int? DeliveryLimitMb, string? Subject, long? BrotliBytes = null);

/// <summary>A file request's session, found for its launch, with the path it asks for, as of <see cref="CheckedAt"/>.</summary>
public sealed record GameFileSession(LaunchRow Launch, string Path, DateTimeOffset CheckedAt)
{
    // Present only after the independent gamelet cookie, revision and parent were resolved.
    internal GameletEntry? Sample { get; init; }
}

/// <summary>
/// The first step of <c>GET</c> and <c>HEAD /{path}</c> on a launch's own origin (<see cref="LaunchId"/>, null on any
/// other host): a safe path (empty is <c>index.html</c>), storage that can serve files, and the unexpired launch the
/// session belongs to. The endpoint then counts the request against the launch's player before
/// <see cref="GetGameFileQuery"/> rechecks access, which is a control-plane call with a control plane.
/// </summary>
public sealed record FindGameFileSessionQuery(Guid? LaunchId, string? FilePath, string? Session)
    : IRequest<DeliveryResult<GameFileSession>>;

public sealed class FindGameFileSessionQueryHandler(
    IGameDeliveryConfig delivery, ILaunchStore launches, TimeProvider clock)
    : IRequestHandler<FindGameFileSessionQuery, DeliveryResult<GameFileSession>>
{
    public async Task<DeliveryResult<GameFileSession>> Handle(FindGameFileSessionQuery request,
        CancellationToken cancellationToken)
    {
        if (request.LaunchId is not { } launchId)
            return DeliveryOutcome.NotFound;
        var path = string.IsNullOrWhiteSpace(request.FilePath) ? "index.html" : request.FilePath;
        if (!PackagePath.IsSafe(path))
            return DeliveryOutcome.NotFound;
        if (!delivery.CanServeFiles)
            return DeliveryOutcome.Unavailable;
        if (!LaunchTokens.IsWellFormed(request.Session))
            return DeliveryOutcome.NotFound;
        var now = clock.GetUtcNow();
        var launch = await launches.FindBySessionAsync(launchId, LaunchTokens.Hash(request.Session!), now,
            cancellationToken);
        return launch is null
            ? DeliveryOutcome.NotFound
            : DeliveryResult<GameFileSession>.Ok(new GameFileSession(launch, path, now));
    }
}

/// <summary>
/// The rest of every <c>GET</c> and <c>HEAD /{path}</c> on a launch's own origin, for a found session: it rechecks
/// access to the game and the file's presence in the validated release. A session keeps its release after
/// the publisher activates another one, so a game in progress can still load its files. Deleting the release
/// or hiding the game ends access.
/// </summary>
public sealed record GetGameFileQuery(GameFileSession Session) : IRequest<DeliveryResult<GameFileGrant>>;

public sealed class GetGameFileQueryHandler(
    IGameDeliveryConfig delivery, GameReadService access, ILaunchStore launches)
    : IRequestHandler<GetGameFileQuery, DeliveryResult<GameFileGrant>>
{
    public async Task<DeliveryResult<GameFileGrant>> Handle(GetGameFileQuery request,
        CancellationToken cancellationToken)
    {
        var (launch, path, _) = request.Session;
        var sample = request.Session.Sample;
        var read = sample is null
            ? await access.ReadAsync(launch.GameId, launch.Subject, launch.Preview, cancellationToken, launch.ApprovedNotice)
            : await access.ReadSampleAsync(launch.GameId, launch.Subject, launch.Preview, false, cancellationToken, launch.ApprovedNotice);
        if (read.Game is null) return DeliveryOutcome.NotFound;
        // The declaration and staged preview trees are control data, not public runtime files.
        // Reserve them even for sessions pinned across a release switch.
        if (sample is null && !launch.Preview &&
            (path.StartsWith("previews/", StringComparison.OrdinalIgnoreCase) ||
             path.Equals(GamePackageManifest.FileName, StringComparison.OrdinalIgnoreCase)))
            return DeliveryOutcome.NotFound;
        if (sample is not null && (sample.Mode != null || access.Paid(read.Game)))
        {
            if (!sample.Available || sample.ReleaseId != launch.ReleaseId || !GameletDeclaration.IsSlug(sample.Slug) ||
                !await access.OpensPartAsync(read.Game, sample.Standalone, launch.Subject, launch.Preview, cancellationToken, launch.ApprovedNotice))
                return DeliveryOutcome.NotFound;
            // A free preview is isolated just like a paid one, including when the viewer owns the title.
            if (sample.Mode != null) path = $"previews/{sample.Slug}/" + path;
            else if (sample.Standalone) path = PaidTitles.SampleRoot(sample.Excerpt, sample.Slug) + path;
            if (!PackagePath.IsSafe(path)) return DeliveryOutcome.NotFound;
        }
        var file = await launches.FindFileAsync(launch.GameId, launch.ReleaseId, path, cancellationToken);
        if (file is null)
            return DeliveryOutcome.NotFound;
        if (!delivery.HasFile(launch.ReleaseId, path))
            return DeliveryOutcome.FileUnavailable;
        return DeliveryResult<GameFileGrant>.Ok(new GameFileGrant(launch.ReleaseId, path, file.Bytes, file.Sha256,
            read.Game.Access.WorkspaceId, read.Entitlement?.DeliveryLimitMb, launch.Subject, file.BrotliBytes));
    }
}

/// <summary>
/// After a granted file request: renews a player's session in its last hour (<see cref="LaunchTokens.Renewal"/>).
/// Returns the new expiry, for the endpoint to send the session cookie again, or null.
/// </summary>
public sealed record RenewGameSessionCommand(GameFileSession Session) : IRequest<DateTimeOffset?>;

public sealed class RenewGameSessionCommandHandler(ILaunchStore launches)
    : IRequestHandler<RenewGameSessionCommand, DateTimeOffset?>
{
    public async Task<DateTimeOffset?> Handle(RenewGameSessionCommand request, CancellationToken cancellationToken)
    {
        var (launch, now) = (request.Session.Launch, request.Session.CheckedAt);
        return LaunchTokens.Renewal(launch, now) is { } renewed &&
               await launches.RenewSessionAsync(launch.Id, now, renewed, cancellationToken)
            ? renewed
            : null;
    }
}

/// <summary>
/// Counts a file as downloaded, for players and editors, unless there is no room for it (<see cref="IDeliveryMeter"/>).
/// </summary>
public sealed record ReserveDeliveryCommand(GameFileGrant Grant, long Bytes) : IRequest<DownloadRoom>;

public sealed class ReserveDeliveryCommandHandler(IDeliveryMeter meter) : IRequestHandler<ReserveDeliveryCommand, DownloadRoom>
{
    public Task<DownloadRoom> Handle(ReserveDeliveryCommand request, CancellationToken cancellationToken) =>
        meter.CountAsync(request.Grant.WorkspaceId, request.Grant.DeliveryLimitMb, request.Grant.Subject,
            request.Bytes, cancellationToken);
}
