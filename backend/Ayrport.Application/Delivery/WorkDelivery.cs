using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Plays;
using Ayrport.Application.Previews;
using Ayrport.Application.Publishing;
using FluentValidation;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Application.Delivery;

/// <summary>Work delivery as this deployment configures it (<c>WorkDelivery:*</c>, <c>Storage:Mode</c>).</summary>
public interface IWorkDeliveryConfig
{
    /// <summary>Launches are allowed (<c>WorkDelivery:Enabled</c>).</summary>
    bool Enabled { get; }

    /// <summary>Release files can be served: storage is local or a bucket.</summary>
    bool CanServeFiles { get; }

    /// <summary>The release's file is in storage now. A bucket is trusted to have what a release lists.</summary>
    bool HasFile(Guid releaseId, string path);

    /// <summary>The digests of the operator's engine files (<c>WorkDelivery:SharedLibraries</c>), which each visitor gets once.</summary>
    IReadOnlyCollection<string> EngineFiles { get; }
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
/// <param name="Test">A maker tries a version. It has its own scores and achievements, and is no play.</param>
/// <param name="Preview">The preview it opened, by its name in the file. Null for the whole work.</param>
/// <param name="Files">The only files that this preview can load (PRE-8). Null for all of the version.</param>
public sealed record LaunchRow(Guid Id, Guid WorkId, Guid ReleaseId, string? Subject, bool Test, string? Preview = null,
    IReadOnlyList<string>? Files = null, string? ApprovedNotice = null, DateTimeOffset? RedeemedAt = null,
    DateTimeOffset? SessionExpiresAt = null);

/// <param name="ShownAt">Null for a preview that was loaded ahead, until the person gets there.</param>
public sealed record NewLaunch(LaunchRow Launch, string TicketHash, DateTimeOffset TicketExpiresAt, DateTimeOffset? ShownAt);

/// <summary>A file of a version on its way to a browser.</summary>
/// <param name="BrotliBytes">The size of its Brotli copy, when it has one.</param>
public sealed record DeliveredFile(long Bytes, string Sha256, string Type, long? BrotliBytes = null);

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

    /// <summary>The person got to what was loaded ahead. Counts once, and only while its session lasts.</summary>
    Task<bool> ShowAsync(Guid workId, Guid launchId, string? subject, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>
    /// The file with exactly this name in the title's version, while that version is validated (not deleted by its
    /// publisher or the retention policy); null otherwise.
    /// </summary>
    Task<DeliveredFile?> FindFileAsync(Guid workId, Guid releaseId, string path, CancellationToken ct = default);

    /// <summary>The name of the page that this validated version of the title begins with.</summary>
    Task<string?> FindEntryAsync(Guid workId, Guid releaseId, CancellationToken ct = default);

    /// <summary>What a version's files weigh together, or only <paramref name="files"/>, without those in <paramref name="except"/>.</summary>
    Task<long> SizeAsync(Guid releaseId, IReadOnlyCollection<string>? files, IReadOnlyCollection<string> except,
        CancellationToken ct = default);
}

/// <summary>Launch tickets and session tokens: 256 random bits, base64url; only hashes are stored.</summary>
public static class LaunchTokens
{
    public static readonly TimeSpan TicketLifetime = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan PlaySession = TimeSpan.FromHours(2);

    /// <summary>A preview takes a minute or two, but somebody may stop in the middle to answer a call.</summary>
    public static readonly TimeSpan PreviewSession = TimeSpan.FromMinutes(30);

    /// <summary>A player's session is renewed by a file request in its last hour...</summary>
    public static readonly TimeSpan RenewalWindow = TimeSpan.FromHours(1);

    /// <summary>...for another <see cref="PlaySession"/>, up to this long after it was redeemed.</summary>
    public static readonly TimeSpan MaxPlaySession = TimeSpan.FromHours(12);

    /// <summary>
    /// The later expiry a session gets from a request at <paramref name="now"/>: only in its last <see cref="RenewalWindow"/>,
    /// never past <see cref="MaxPlaySession"/> from its redemption, and never for a preview.
    /// </summary>
    public static DateTimeOffset? Renewal(LaunchRow launch, DateTimeOffset now)
    {
        if (launch.Preview is not null || launch.RedeemedAt is not { } redeemed ||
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

/// <summary>What a player says about a version before it starts, and what its messages are checked against (VER-5).</summary>
/// <param name="Chapters">Null in a preview, like the boards and the achievements: progress is closed there (PRE-4).</param>
public sealed record LaunchedContents(Guid Id, string Version, string Fingerprint, string Title, string Language, string? Action,
    WorkDisplay? Display, IReadOnlyList<string>? Requires, IReadOnlyList<string>? Uses, IReadOnlyList<ChapterName>? Chapters,
    IReadOnlyList<WorkBoard>? Boards, IReadOnlyList<LaunchedAchievement>? Achievements)
{
    public static LaunchedContents Of(WorkContents contents, string fingerprint, bool preview) => new(contents.Id, contents.Version,
        fingerprint, contents.Title, contents.Language, contents.Action, contents.Display, contents.Requires, contents.Uses,
        preview ? null : [.. contents.Chapters.Select(ChapterName.Of)], preview ? null : contents.Boards,
        preview ? null : [.. contents.Achievements.Select(one => new LaunchedAchievement(one.Id, one.Title, one.Hidden))]);
}

/// <summary>An achievement in a launch, where the player says that it is unlocked. A hidden one has its title too: it isn't a secret, only a surprise.</summary>
public sealed record LaunchedAchievement(string Id, string Title, bool Hidden);

public sealed record LaunchedPreview(string Id, string Mode, string Title, string? Objective, int Seconds, string? ContinueAt);

/// <summary>A new launch: its id (the origin's label), its ticket, what to open, and whether progress can be kept.</summary>
/// <param name="Entry">The address inside the work that opens the work, the chapter or the preview.</param>
/// <param name="Bytes">What it can load, without the engine that is kept for all works.</param>
public sealed record IssuedLaunch(Guid LaunchId, Guid ReleaseId, string Ticket, DateTimeOffset ExpiresAt, string Entry,
    string? Chapter, long Bytes, bool CanSave, LaunchedPreview? Preview, LaunchedContents Contents);

/// <summary>
/// <c>POST /api/works/{workId}/launch</c>: a player opens the active version, from its start, at a chapter or at a preview. With
/// <see cref="Test"/> an editor tries it, or the version that <see cref="ReleaseId"/> names, before anyone else gets it.
/// </summary>
/// <param name="Ahead">Loads a preview before the person gets there (<see cref="ShowLaunchCommand"/>).</param>
public sealed record LaunchWorkCommand(string? Subject, Guid WorkId, string? Chapter = null, string? Preview = null,
    bool Test = false, Guid? ReleaseId = null, bool Ahead = false) : IRequest<DeliveryResult<IssuedLaunch>>;

public sealed class LaunchWorkCommandValidator : AbstractValidator<LaunchWorkCommand>
{
    public LaunchWorkCommandValidator()
    {
        RuleFor(x => x.Chapter).Null().When(x => x.Preview is not null).WithMessage("Open a chapter or a preview, not both.");
        RuleFor(x => x.ReleaseId).Null().When(x => !x.Test).WithMessage("Only a test can open a version that you choose.");
        RuleFor(x => x.Ahead).Equal(false).When(x => x.Preview is null).WithMessage("Only a preview can be loaded ahead.");
    }
}

public sealed class LaunchWorkCommandHandler(
    IWorkDeliveryConfig delivery, WorkReadService access, IStudioWorkStore works, IWorkReleaseStore releases,
    ILaunchStore launches, IPreviewStore previews, IUnitOfWork unitOfWork, IDeliveryMeter meter, TimeProvider clock)
    : IRequestHandler<LaunchWorkCommand, DeliveryResult<IssuedLaunch>>
{
    public async Task<DeliveryResult<IssuedLaunch>> Handle(LaunchWorkCommand request,
        CancellationToken cancellationToken)
    {
        if (!delivery.Enabled || !delivery.CanServeFiles)
            return DeliveryOutcome.Unavailable;
        // A preview of a title for sale is what it shows before it is bought.
        var read = request.Preview is null
            ? await access.ReadToPlayAsync(request.WorkId, request.Subject, request.Test, cancellationToken, offer: OfferWanted.Sale)
            : await access.ReadSampleAsync(request.WorkId, request.Subject, request.Test, toPlay: true, cancellationToken);
        if (read.Unbought is { } unbought)
        {
            if (unbought.Binding?.Sale == true &&
                !await meter.MayStartAsync(unbought.Access.WorkspaceId, read.Entitlement?.DeliveryLimitMb,
                    request.Subject, cancellationToken))
                return DeliveryOutcome.VisitorDownloadLimit;
            return new DeliveryResult<IssuedLaunch>(DeliveryOutcome.PurchaseRequired)
                { PurchaseUrl = unbought.Purchase?.Url };
        }
        if (read.Work is null)
            return read.Decision == AccessDecision.DownloadLimit
                ? DeliveryOutcome.DownloadLimit
                : DeliveryOutcome.NotFound;
        if (!await meter.MayStartAsync(read.Work.Access.WorkspaceId, read.Entitlement?.DeliveryLimitMb, request.Subject, cancellationToken))
            return DeliveryOutcome.VisitorDownloadLimit;
        var selected = request.ReleaseId ??
            (await works.FindAsync(request.WorkId, edit: false, cancellationToken))?.ActiveReleaseId;
        if (selected is not { } releaseId ||
            await releases.FindReleaseAsync(request.WorkId, releaseId, validatedOnly: true, edit: false, cancellationToken) is not
                { Contents: { } contents } release)
            return DeliveryOutcome.NotFound;

        // A link to a chapter that this version has no more still opens the work, at its start.
        var chapter = contents.Chapters.SingleOrDefault(one => one.Id == request.Chapter);
        var preview = contents.Previews.SingleOrDefault(one => one.Id == request.Preview);
        if (request.Preview is not null && preview is null ||
            preview is not null && !request.Test && !(await previews.IsShownAsync(request.WorkId, preview.Id, cancellationToken) &&
                await access.OpensPreviewsAsync(read.Work, releaseId, cancellationToken)))
            return DeliveryOutcome.NotFound;

        var ticket = LaunchTokens.Create();
        var now = clock.GetUtcNow();
        var expiresAt = now.Add(LaunchTokens.TicketLifetime);
        var launch = new LaunchRow(Guid.NewGuid(), request.WorkId, releaseId, request.Subject, request.Test, preview?.Id,
            preview?.Files, read.Work.Content.NoticeVersion());
        launches.Add(new NewLaunch(launch, LaunchTokens.Hash(ticket), expiresAt, request.Ahead ? null : now));
        await unitOfWork.SaveAsync(SaveConflict.None, cancellationToken);
        return DeliveryResult<IssuedLaunch>.Ok(new IssuedLaunch(launch.Id, releaseId, ticket, expiresAt,
            preview?.Entry ?? chapter?.Entry ?? contents.Entry, chapter?.Id,
            await launches.SizeAsync(releaseId, preview?.Files, delivery.EngineFiles, cancellationToken),
            CanSave: request.Subject is not null && preview is null,
            preview is null ? null : new LaunchedPreview(preview.Id, preview.Mode, preview.Title, preview.Objective, preview.Seconds,
                preview.ContinueAt),
            LaunchedContents.Of(contents, release.Fingerprint, preview is not null)));
    }
}

/// <summary>
/// <c>POST /api/works/{workId}/launches/{launchId}/shown</c>: the person got to a preview that was loaded ahead. The answer is
/// the same for a launch that isn't theirs, so it tells nothing about launches.
/// </summary>
public sealed record ShowLaunchCommand(string? Subject, Guid WorkId, Guid LaunchId) : IRequest<bool>;

public sealed class ShowLaunchCommandHandler(ILaunchStore launches, TimeProvider clock) : IRequestHandler<ShowLaunchCommand, bool>
{
    public Task<bool> Handle(ShowLaunchCommand request, CancellationToken cancellationToken) =>
        launches.ShowAsync(request.WorkId, request.LaunchId, request.Subject, clock.GetUtcNow(), cancellationToken);
}

/// <summary>A ticket found for its launch, as of <see cref="CheckedAt"/>.</summary>
public sealed record LaunchTicket(LaunchRow Launch, DateTimeOffset CheckedAt);

/// <summary>
/// The first step of <c>POST /__ayr/{key}/session</c> on a launch's own origin (<see cref="LaunchId"/>, null on any other
/// host): the unredeemed, unexpired launch the ticket belongs to. The endpoint then counts the redemption against the
/// launch's player before <see cref="RedeemLaunchCommand"/> checks access and spends the ticket.
/// </summary>
public sealed record FindLaunchTicketQuery(Guid? LaunchId, string? Ticket) : IRequest<DeliveryResult<LaunchTicket>>;

public sealed class FindLaunchTicketQueryValidator : AbstractValidator<FindLaunchTicketQuery>
{
    public FindLaunchTicketQueryValidator() =>
        // Another host has no session route at all, whatever it is sent.
        RuleFor(x => x.Ticket).Must(LaunchTokens.IsWellFormed).When(x => x.LaunchId is not null)
            .WithMessage("This launch link isn't valid. Open it again.");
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

/// <summary>A redeemed launch's session token, for the work's own origin until <see cref="ExpiresAt"/>.</summary>
public sealed record WorkSession(string Token, DateTimeOffset ExpiresAt);

/// <summary>
/// Exchanges a single-use ticket for a session after rechecking access. A player needs the same active release. An editor
/// can test any release of this work that is still validated. A player's redeemed launch of the whole work counts as a play
/// (<see cref="IPlayRecorder"/>).
/// </summary>
public sealed record RedeemLaunchCommand(LaunchTicket Ticket) : IRequest<DeliveryResult<WorkSession>>;

public sealed class RedeemLaunchCommandHandler(
    WorkReadService access, IStudioWorkStore works, IWorkReleaseStore releases, ILaunchStore launches,
    IPreviewStore previews, IPlayRecorder plays)
    : IRequestHandler<RedeemLaunchCommand, DeliveryResult<WorkSession>>
{
    public async Task<DeliveryResult<WorkSession>> Handle(RedeemLaunchCommand request,
        CancellationToken cancellationToken)
    {
        var (launch, now) = (request.Ticket.Launch, request.Ticket.CheckedAt);
        if ((await access.ReadLaunchedAsync(launch, cancellationToken)).Work is null ||
            launch is { Preview: { } preview, Test: false } && !await previews.IsShownAsync(launch.WorkId, preview, cancellationToken))
            return DeliveryOutcome.NotFound;
        if (!launch.Test && (await works.FindAsync(launch.WorkId, edit: false, cancellationToken))?.ActiveReleaseId != launch.ReleaseId ||
            await releases.FindReleaseAsync(launch.WorkId, launch.ReleaseId, validatedOnly: true, edit: false, cancellationToken) is null)
            return DeliveryOutcome.ReleaseChanged;
        var session = LaunchTokens.Create();
        var expiresAt = now.Add(launch.Preview is null ? LaunchTokens.PlaySession : LaunchTokens.PreviewSession);
        if (!await launches.RedeemAsync(launch.Id, LaunchTokens.Hash(session), now, expiresAt, cancellationToken))
            return DeliveryOutcome.LaunchExpired;
        if (launch is { Test: false, Preview: null })
            await plays.RecordAsync(new StartedPlay(launch.Id, launch.WorkId, launch.ReleaseId, launch.Subject, now),
                cancellationToken);
        return DeliveryResult<WorkSession>.Ok(new WorkSession(session, expiresAt));
    }
}

/// <summary>A file the session may get, and its workspace's monthly download limit.</summary>
public sealed record WorkFileGrant(Guid ReleaseId, string Path, DeliveredFile File, string WorkspaceId, int? DeliveryLimitMb,
    string? Subject) : IMeteredFile;

/// <summary>A file request's session, found for its launch, with the path it asks for, as of <see cref="CheckedAt"/>.</summary>
public sealed record WorkFileSession(LaunchRow Launch, string Path, DateTimeOffset CheckedAt);

/// <summary>
/// The first step of <c>GET</c> and <c>HEAD /{path}</c> on a launch's own origin (<see cref="LaunchId"/>, null on any
/// other host): storage that can serve files, and the unexpired launch the session belongs to. The endpoint then counts the
/// request against the launch's player before <see cref="GetWorkFileQuery"/> rechecks access, which asks Accounts.
/// </summary>
public sealed record FindWorkFileSessionQuery(Guid? LaunchId, string? FilePath, string? Session)
    : IRequest<DeliveryResult<WorkFileSession>>;

public sealed class FindWorkFileSessionQueryHandler(
    IWorkDeliveryConfig delivery, ILaunchStore launches, TimeProvider clock)
    : IRequestHandler<FindWorkFileSessionQuery, DeliveryResult<WorkFileSession>>
{
    public async Task<DeliveryResult<WorkFileSession>> Handle(FindWorkFileSessionQuery request,
        CancellationToken cancellationToken)
    {
        // The address without a name isn't index.html: it is no file (RUN-6).
        if (request.LaunchId is not { } launchId || request.FilePath is not { Length: > 0 and <= PackagePath.MaxLength } path)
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
            : DeliveryResult<WorkFileSession>.Ok(new WorkFileSession(launch, path, now));
    }
}

/// <summary>
/// The rest of every <c>GET</c> and <c>HEAD /{path}</c> on a launch's own origin, for a found session: it rechecks
/// access to the work and the file's presence in the validated release. A session keeps its release after
/// the publisher activates another one, so a work in progress can still load its files. Deleting the release
/// or hiding the work ends access, and so does turning off the preview that a session opened.
/// </summary>
public sealed record GetWorkFileQuery(WorkFileSession Session) : IRequest<DeliveryResult<WorkFileGrant>>;

public sealed class GetWorkFileQueryHandler(
    IWorkDeliveryConfig delivery, WorkReadService access, ILaunchStore launches, IPreviewStore previews)
    : IRequestHandler<GetWorkFileQuery, DeliveryResult<WorkFileGrant>>
{
    public async Task<DeliveryResult<WorkFileGrant>> Handle(GetWorkFileQuery request,
        CancellationToken cancellationToken)
    {
        var (launch, path, _) = request.Session;
        var read = await access.ReadLaunchedAsync(launch, cancellationToken);
        // A preview gets only what it names, for everyone, also for a maker who tests it. It ends when its maker turns it off.
        if (read.Work is null || launch.Files?.Contains(path) == false ||
            launch is { Preview: { } preview, Test: false } && !await previews.IsShownAsync(launch.WorkId, preview, cancellationToken) ||
            await launches.FindFileAsync(launch.WorkId, launch.ReleaseId, path, cancellationToken) is not { } file)
            return DeliveryOutcome.NotFound;
        if (!delivery.HasFile(launch.ReleaseId, path))
            return DeliveryOutcome.FileUnavailable;
        return DeliveryResult<WorkFileGrant>.Ok(new WorkFileGrant(launch.ReleaseId, path, file,
            read.Work.Access.WorkspaceId, read.Entitlement?.DeliveryLimitMb, launch.Subject));
    }
}

/// <summary>
/// After a granted file request: renews a player's session in its last hour (<see cref="LaunchTokens.Renewal"/>).
/// Returns the new expiry, for the endpoint to send the session cookie again, or null.
/// </summary>
public sealed record RenewWorkSessionCommand(WorkFileSession Session) : IRequest<DateTimeOffset?>;

public sealed class RenewWorkSessionCommandHandler(ILaunchStore launches)
    : IRequestHandler<RenewWorkSessionCommand, DateTimeOffset?>
{
    public async Task<DateTimeOffset?> Handle(RenewWorkSessionCommand request, CancellationToken cancellationToken)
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
public sealed record ReserveDeliveryCommand(IMeteredFile File, long Bytes) : IRequest<DownloadRoom>;

/// <summary>A file that may be sent: whose downloads it counts as, and to whom it goes.</summary>
public interface IMeteredFile
{
    string WorkspaceId { get; }
    int? DeliveryLimitMb { get; }
    string? Subject { get; }
}

public sealed class ReserveDeliveryCommandHandler(IDeliveryMeter meter) : IRequestHandler<ReserveDeliveryCommand, DownloadRoom>
{
    public Task<DownloadRoom> Handle(ReserveDeliveryCommand request, CancellationToken cancellationToken) =>
        meter.CountAsync(request.File.WorkspaceId, request.File.DeliveryLimitMb, request.File.Subject,
            request.Bytes, cancellationToken);
}
