using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Delivery;

/// <summary>One ephemeral authorization to deliver one gamelet revision, never a full game session.</summary>
/// <param name="ApprovedNotice">The content notice that was confirmed when it was issued. The game's own origin gets no cookie of the app.</param>
public sealed record GameletAttempt(Guid Id, Guid GameId, Guid GameletId, Guid RevisionId,
    string? Subject, bool Preview, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt,
    Guid ReleaseId = default, string? ApprovedNotice = null);

public sealed record GameletEntry(string Slug, Guid ReleaseId, long? PackageBytes, bool Excerpt = false,
    bool Standalone = false, long? SampleBytes = null, string? Mode = null, string? RouteId = null)
{
    public bool SupportsWins => !Excerpt && Mode is null or "challenge";
    public bool Available => Mode is null || Standalone;
}
public sealed record IssuedGamelet(Guid LaunchId, string Ticket, string BridgeNonce, DateTimeOffset ExpiresAt,
    bool CanSave, GameletEntry Entry);

public sealed record GameletProgress(Guid GameId, Guid[] CompletedIds, int Total);
public sealed record GameletWin(Guid GameId, Guid GameletId, bool Completed, bool FirstWin, string? AchievementId);

public interface IGameletLaunchStore
{
    Task<GameletEntry?> ResolveAsync(GameletAttempt attempt, string? keyWorkspace, CancellationToken ct);
    Task<string?> ContinuationAsync(Guid storyId, Guid releaseId, Guid? excerptId, Guid revisionId,
        bool preview, CancellationToken ct);
    Task<bool> AddAsync(GameletAttempt attempt, string ticketHash, CancellationToken ct);
    Task<GameletAttempt?> FindAsync(Guid launchId, string hash, bool ticket, DateTimeOffset now, CancellationToken ct);
    Task<bool> RedeemAsync(Guid launchId, string sessionHash, DateTimeOffset now, CancellationToken ct);
    Task<bool> ServedAsync(Guid id, DateTimeOffset now, CancellationToken ct);
    Task MarkGameServedAsync(Guid launchId, DateTimeOffset now, CancellationToken ct);
    Task<GameletWin?> WinInGameAsync(Guid gameId, string slug, Guid launchId, string subject, DateTimeOffset now,
        CancellationToken ct);
    Task<GameletProgress> ProgressAsync(Guid gameId, string subject, CancellationToken ct);
    Task<GameletWin?> WinAsync(Guid gameId, Guid gameletId, Guid launchId, string subject, DateTimeOffset now,
        CancellationToken ct);
}

public sealed record LaunchGamelet(string? Subject, string? KeyWorkspace, Guid GameId, Guid GameletId,
    Guid RevisionId, bool Preview, bool Excerpt = false) : IRequest<DeliveryResult<IssuedGamelet>>;
/// <summary>
/// The unredeemed attempt a ticket belongs to. The endpoint counts the redemption against its player before
/// <see cref="RedeemGamelet"/> checks access and spends the ticket, as a game's session route does.
/// </summary>
public sealed record FindGameletTicket(Guid Id, string? Ticket) : IRequest<DeliveryResult<GameletAttempt>>;
public sealed record RedeemGamelet(GameletAttempt Attempt) : IRequest<DeliveryResult<GameletSession>>;
public sealed record GameletSession(string Token, DateTimeOffset ExpiresAt, GameletEntry Entry);
public sealed record FindProjectFileSession(Guid? LaunchId, string? FilePath, string? Session)
    : IRequest<DeliveryResult<GameFileSession>>;
public sealed record MarkProjectServed(Guid LaunchId) : IRequest<bool>;
public sealed record MarkGameServed(Guid LaunchId) : IRequest;
public sealed record WinInGame(Guid GameId, string Slug, Guid LaunchId, string Subject) : IRequest<GameletWin?>;
public sealed record WinGamelet(Guid GameId, Guid GameletId, Guid LaunchId, string Subject)
    : IRequest<GameletWin?>;
public sealed record ReadGameletProgress(Guid GameId, string Subject) : IRequest<GameletProgress?>;

public sealed class GameletDeliveryHandler(
    IGameDeliveryConfig delivery, GameReadService access, IGameletLaunchStore store, IDeliveryMeter meter,
    TimeProvider clock)
    : IRequestHandler<LaunchGamelet, DeliveryResult<IssuedGamelet>>,
      IRequestHandler<FindGameletTicket, DeliveryResult<GameletAttempt>>,
      IRequestHandler<RedeemGamelet, DeliveryResult<GameletSession>>,
      IRequestHandler<FindProjectFileSession, DeliveryResult<GameFileSession>>,
      IRequestHandler<MarkProjectServed, bool>,
      IRequestHandler<MarkGameServed>,
      IRequestHandler<WinInGame, GameletWin?>,
      IRequestHandler<WinGamelet, GameletWin?>,
      IRequestHandler<ReadGameletProgress, GameletProgress?>
{
    // Short games may pause mid-attempt to read a discussion or answer a call.
    private static readonly TimeSpan AttemptLifetime = TimeSpan.FromMinutes(30);

    public async Task<DeliveryResult<IssuedGamelet>> Handle(LaunchGamelet request, CancellationToken ct)
    {
        if (!delivery.Enabled || !delivery.CanServeFiles) return DeliveryOutcome.Unavailable;
        if (request.KeyWorkspace != null && !request.Preview) return DeliveryOutcome.NotFound;

        var now = clock.GetUtcNow();
        var attempt = new GameletAttempt(Guid.NewGuid(), request.GameId, request.GameletId, request.RevisionId,
            request.Subject, request.Preview, now, now + AttemptLifetime);
        var entry = await store.ResolveAsync(attempt, request.KeyWorkspace, ct);
        if (entry == null || !entry.Available || entry.Excerpt != request.Excerpt) return DeliveryOutcome.NotFound;
        attempt = attempt with { ReleaseId = entry.ReleaseId };
        var read = await access.ReadSampleAsync(attempt.GameId, attempt.Subject, attempt.Preview, true, ct);
        if (read.Game == null)
            return read.Decision == AccessDecision.DownloadLimit
                ? DeliveryOutcome.DownloadLimit : DeliveryOutcome.NotFound;
        if (!await access.OpensPartAsync(read.Game, entry.Standalone, attempt.Subject, attempt.Preview, ct))
            return DeliveryOutcome.NotFound;
        if (entry.Standalone && (entry.Mode != null || access.Paid(read.Game))) entry = entry with { PackageBytes = entry.SampleBytes };
        if (!await meter.MayStartAsync(read.Game.Access.WorkspaceId, read.Entitlement?.DeliveryLimitMb, attempt.Subject, ct))
            return DeliveryOutcome.VisitorDownloadLimit;
        attempt = attempt with { ApprovedNotice = read.Game.Rating.NoticeVersion() };

        var ticket = LaunchTokens.Create();
        if (!await store.AddAsync(attempt, LaunchTokens.Hash(ticket), ct)) return DeliveryOutcome.NotFound;
        return DeliveryResult<IssuedGamelet>.Ok(new IssuedGamelet(attempt.Id, ticket, LaunchTokens.Create(),
            now + LaunchTokens.TicketLifetime, !attempt.Preview && entry.SupportsWins && attempt.Subject != null, entry));
    }

    public async Task<DeliveryResult<GameletAttempt>> Handle(FindGameletTicket request, CancellationToken ct)
    {
        if (!LaunchTokens.IsWellFormed(request.Ticket)) return DeliveryOutcome.NotFound;
        var attempt = await store.FindAsync(request.Id, LaunchTokens.Hash(request.Ticket!), true, clock.GetUtcNow(), ct);
        return attempt == null ? DeliveryOutcome.NotFound : DeliveryResult<GameletAttempt>.Ok(attempt);
    }

    public async Task<DeliveryResult<GameletSession>> Handle(RedeemGamelet request, CancellationToken ct)
    {
        var attempt = request.Attempt;
        var entry = await store.ResolveAsync(attempt, null, ct);
        if (entry == null || !entry.Available || entry.ReleaseId != attempt.ReleaseId) return DeliveryOutcome.NotFound;
        var read = await access.ReadSampleAsync(attempt.GameId, attempt.Subject, attempt.Preview, true, ct, attempt.ApprovedNotice);
        if (read.Game == null) return DeliveryOutcome.NotFound;
        if (!await access.OpensPartAsync(read.Game, entry.Standalone, attempt.Subject, attempt.Preview, ct, attempt.ApprovedNotice))
            return DeliveryOutcome.NotFound;
        if (entry.Standalone && (entry.Mode != null || access.Paid(read.Game))) entry = entry with { PackageBytes = entry.SampleBytes };
        var session = LaunchTokens.Create();
        if (!await store.RedeemAsync(attempt.Id, LaunchTokens.Hash(session), clock.GetUtcNow(), ct))
            return DeliveryOutcome.NotFound;
        return DeliveryResult<GameletSession>.Ok(new GameletSession(session, attempt.ExpiresAt, entry));
    }

    // Reuse only the validated file path. There is no ordinary launch row, bridge session,
    // save capability, play count or renewable cookie for a project gamelet.
    public async Task<DeliveryResult<GameFileSession>> Handle(FindProjectFileSession request, CancellationToken ct)
    {
        var path = string.IsNullOrWhiteSpace(request.FilePath) ? "index.html" : request.FilePath;
        if (request.LaunchId is not { } id || !PackagePath.IsSafe(path) || !LaunchTokens.IsWellFormed(request.Session))
            return DeliveryOutcome.NotFound;
        if (!delivery.Enabled || !delivery.CanServeFiles) return DeliveryOutcome.Unavailable;
        var now = clock.GetUtcNow();
        var attempt = await store.FindAsync(id, LaunchTokens.Hash(request.Session!), false, now, ct);
        if (attempt == null || await store.ResolveAsync(attempt, null, ct) is not { Available: true } entry || entry.ReleaseId != attempt.ReleaseId)
            return DeliveryOutcome.NotFound;
        var grant = new LaunchRow(id, attempt.GameId, attempt.ReleaseId, attempt.Subject, attempt.Preview,
            ApprovedNotice: attempt.ApprovedNotice);
        return DeliveryResult<GameFileSession>.Ok(new GameFileSession(grant, path, now) { Sample = entry });
    }

    public async Task<bool> Handle(MarkProjectServed request, CancellationToken ct) =>
        await store.ServedAsync(request.LaunchId, clock.GetUtcNow(), ct);

    public async Task Handle(MarkGameServed request, CancellationToken ct)
    {
        await store.MarkGameServedAsync(request.LaunchId, clock.GetUtcNow(), ct);
    }

    public async Task<GameletWin?> Handle(WinInGame request, CancellationToken ct)
    {
        // A successful page delivery has already been metered. A win delivers no further game bytes.
        var read = await access.ReadAsync(request.GameId, request.Subject, false, ct);
        if (read.Game?.Access.Audience != GameAudience.Public || read.Game.Kind != "game") return null;
        return await store.WinInGameAsync(request.GameId, request.Slug, request.LaunchId, request.Subject,
            clock.GetUtcNow(), ct);
    }

    public async Task<GameletWin?> Handle(WinGamelet request, CancellationToken ct)
    {
        var read = await access.ReadSampleAsync(request.GameId, request.Subject, false, false, ct);
        if (read.Game?.Access.Audience != GameAudience.Public || read.Game.Kind != "game") return null;
        return await store.WinAsync(request.GameId, request.GameletId, request.LaunchId, request.Subject,
            clock.GetUtcNow(), ct);
    }

    public async Task<GameletProgress?> Handle(ReadGameletProgress request, CancellationToken ct)
    {
        var read = await access.ReadSampleAsync(request.GameId, request.Subject, false, false, ct);
        return read.Game?.Access.Audience == GameAudience.Public && read.Game.Kind == "game"
            ? await store.ProgressAsync(request.GameId, request.Subject, ct) : null;
    }
}
