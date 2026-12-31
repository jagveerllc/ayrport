using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Delivery;

/// <summary>One ephemeral authorization to deliver one preview revision, never a full work session.</summary>
/// <param name="ApprovedNotice">The content notice that was confirmed when it was issued. The work's own origin gets no cookie of the app.</param>
public sealed record PreviewAttempt(Guid Id, Guid WorkId, Guid PreviewId, Guid RevisionId,
    string? Subject, bool Preview, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt,
    Guid ReleaseId = default, string? ApprovedNotice = null);

/// <param name="PackageBytes">The size of the index.pck this preview loads, its own or a shared one.</param>
/// <param name="Shared">The files it may load from the release outside its folder.</param>
public sealed record PreviewEntry(string Slug, Guid ReleaseId, long? PackageBytes, string Mode, string? RouteId,
    IReadOnlyList<string> Shared)
{
    /// <summary>Only a challenge speaks the work protocol and can be won. Any other preview is a page of its own.</summary>
    public bool Challenge => Mode == "challenge";

    /// <summary>Where the release has what the preview asks for: a shared file, or one of its own folder.</summary>
    public string PathOf(string path) => Shared.Contains(path) ? path : $"previews/{Slug}/{path}";
}
public sealed record IssuedPreview(Guid LaunchId, string Ticket, string BridgeNonce, DateTimeOffset ExpiresAt,
    bool CanSave, PreviewEntry Entry);

public sealed record PreviewProgress(Guid WorkId, Guid[] CompletedIds, int Total);
public sealed record PreviewWin(Guid WorkId, Guid PreviewId, bool Completed, bool FirstWin, string? AchievementId);

public interface IPreviewLaunchStore
{
    Task<PreviewEntry?> ResolveAsync(PreviewAttempt attempt, string? keyWorkspace, CancellationToken ct);
    Task<string?> ContinuationAsync(Guid workId, Guid releaseId, Guid? previewId, Guid revisionId,
        bool preview, CancellationToken ct);
    Task<bool> AddAsync(PreviewAttempt attempt, string ticketHash, CancellationToken ct);
    Task<PreviewAttempt?> FindAsync(Guid launchId, string hash, bool ticket, DateTimeOffset now, CancellationToken ct);
    Task<bool> RedeemAsync(Guid launchId, string sessionHash, DateTimeOffset now, CancellationToken ct);
    Task<bool> ServedAsync(Guid id, DateTimeOffset now, CancellationToken ct);
    Task MarkWorkServedAsync(Guid launchId, DateTimeOffset now, CancellationToken ct);
    Task<PreviewWin?> WinInWorkAsync(Guid workId, string slug, Guid launchId, string subject, DateTimeOffset now,
        CancellationToken ct);
    Task<PreviewProgress> ProgressAsync(Guid workId, string subject, CancellationToken ct);
    Task<PreviewWin?> WinAsync(Guid workId, Guid previewId, Guid launchId, string subject, DateTimeOffset now,
        CancellationToken ct);
}

public sealed record LaunchPreview(string? Subject, string? KeyWorkspace, Guid WorkId, Guid PreviewId,
    Guid RevisionId, bool Preview) : IRequest<DeliveryResult<IssuedPreview>>;
/// <summary>
/// The unredeemed attempt a ticket belongs to. The endpoint counts the redemption against its player before
/// <see cref="RedeemPreview"/> checks access and spends the ticket, as a work's session route does.
/// </summary>
public sealed record FindPreviewTicket(Guid Id, string? Ticket) : IRequest<DeliveryResult<PreviewAttempt>>;
public sealed record RedeemPreview(PreviewAttempt Attempt) : IRequest<DeliveryResult<PreviewSession>>;
public sealed record PreviewSession(string Token, DateTimeOffset ExpiresAt, PreviewEntry Entry);
public sealed record FindProjectFileSession(Guid? LaunchId, string? FilePath, string? Session)
    : IRequest<DeliveryResult<WorkFileSession>>;
public sealed record MarkProjectServed(Guid LaunchId) : IRequest<bool>;
public sealed record MarkWorkServed(Guid LaunchId) : IRequest;
public sealed record WinInWork(Guid WorkId, string Slug, Guid LaunchId, string Subject) : IRequest<PreviewWin?>;
public sealed record WinPreview(Guid WorkId, Guid PreviewId, Guid LaunchId, string Subject)
    : IRequest<PreviewWin?>;
public sealed record ReadPreviewProgress(Guid WorkId, string Subject) : IRequest<PreviewProgress?>;

public sealed class PreviewDeliveryHandler(
    IWorkDeliveryConfig delivery, WorkReadService access, IPreviewLaunchStore store, IDeliveryMeter meter,
    TimeProvider clock)
    : IRequestHandler<LaunchPreview, DeliveryResult<IssuedPreview>>,
      IRequestHandler<FindPreviewTicket, DeliveryResult<PreviewAttempt>>,
      IRequestHandler<RedeemPreview, DeliveryResult<PreviewSession>>,
      IRequestHandler<FindProjectFileSession, DeliveryResult<WorkFileSession>>,
      IRequestHandler<MarkProjectServed, bool>,
      IRequestHandler<MarkWorkServed>,
      IRequestHandler<WinInWork, PreviewWin?>,
      IRequestHandler<WinPreview, PreviewWin?>,
      IRequestHandler<ReadPreviewProgress, PreviewProgress?>
{
    // Short works may pause mid-attempt to read a discussion or answer a call.
    private static readonly TimeSpan AttemptLifetime = TimeSpan.FromMinutes(30);

    public async Task<DeliveryResult<IssuedPreview>> Handle(LaunchPreview request, CancellationToken ct)
    {
        if (!delivery.Enabled || !delivery.CanServeFiles) return DeliveryOutcome.Unavailable;
        if (request.KeyWorkspace != null && !request.Preview) return DeliveryOutcome.NotFound;

        var now = clock.GetUtcNow();
        var attempt = new PreviewAttempt(Guid.NewGuid(), request.WorkId, request.PreviewId, request.RevisionId,
            request.Subject, request.Preview, now, now + AttemptLifetime);
        var entry = await store.ResolveAsync(attempt, request.KeyWorkspace, ct);
        if (entry == null) return DeliveryOutcome.NotFound;
        attempt = attempt with { ReleaseId = entry.ReleaseId };
        var read = await access.ReadSampleAsync(attempt.WorkId, attempt.Subject, attempt.Preview, true, ct);
        if (read.Work == null)
            return read.Decision == AccessDecision.DownloadLimit
                ? DeliveryOutcome.DownloadLimit : DeliveryOutcome.NotFound;
        if (!await meter.MayStartAsync(read.Work.Access.WorkspaceId, read.Entitlement?.DeliveryLimitMb, attempt.Subject, ct))
            return DeliveryOutcome.VisitorDownloadLimit;
        attempt = attempt with { ApprovedNotice = read.Work.Rating.NoticeVersion() };

        var ticket = LaunchTokens.Create();
        if (!await store.AddAsync(attempt, LaunchTokens.Hash(ticket), ct)) return DeliveryOutcome.NotFound;
        return DeliveryResult<IssuedPreview>.Ok(new IssuedPreview(attempt.Id, ticket, LaunchTokens.Create(),
            now + LaunchTokens.TicketLifetime, !attempt.Preview && entry.Challenge && attempt.Subject != null, entry));
    }

    public async Task<DeliveryResult<PreviewAttempt>> Handle(FindPreviewTicket request, CancellationToken ct)
    {
        if (!LaunchTokens.IsWellFormed(request.Ticket)) return DeliveryOutcome.NotFound;
        var attempt = await store.FindAsync(request.Id, LaunchTokens.Hash(request.Ticket!), true, clock.GetUtcNow(), ct);
        return attempt == null ? DeliveryOutcome.NotFound : DeliveryResult<PreviewAttempt>.Ok(attempt);
    }

    public async Task<DeliveryResult<PreviewSession>> Handle(RedeemPreview request, CancellationToken ct)
    {
        var attempt = request.Attempt;
        var entry = await store.ResolveAsync(attempt, null, ct);
        if (entry == null || entry.ReleaseId != attempt.ReleaseId) return DeliveryOutcome.NotFound;
        var read = await access.ReadSampleAsync(attempt.WorkId, attempt.Subject, attempt.Preview, true, ct, attempt.ApprovedNotice);
        if (read.Work == null) return DeliveryOutcome.NotFound;
        var session = LaunchTokens.Create();
        if (!await store.RedeemAsync(attempt.Id, LaunchTokens.Hash(session), clock.GetUtcNow(), ct))
            return DeliveryOutcome.NotFound;
        return DeliveryResult<PreviewSession>.Ok(new PreviewSession(session, attempt.ExpiresAt, entry));
    }

    // Reuse only the validated file path. There is no ordinary launch row, bridge session,
    // save capability, play count or renewable cookie for a project preview.
    public async Task<DeliveryResult<WorkFileSession>> Handle(FindProjectFileSession request, CancellationToken ct)
    {
        var path = string.IsNullOrWhiteSpace(request.FilePath) ? "index.html" : request.FilePath;
        if (request.LaunchId is not { } id || !PackagePath.IsSafe(path) || !LaunchTokens.IsWellFormed(request.Session))
            return DeliveryOutcome.NotFound;
        if (!delivery.Enabled || !delivery.CanServeFiles) return DeliveryOutcome.Unavailable;
        var now = clock.GetUtcNow();
        var attempt = await store.FindAsync(id, LaunchTokens.Hash(request.Session!), false, now, ct);
        if (attempt == null || await store.ResolveAsync(attempt, null, ct) is not { } entry || entry.ReleaseId != attempt.ReleaseId)
            return DeliveryOutcome.NotFound;
        var grant = new LaunchRow(id, attempt.WorkId, attempt.ReleaseId, attempt.Subject, attempt.Preview,
            ApprovedNotice: attempt.ApprovedNotice);
        return DeliveryResult<WorkFileSession>.Ok(new WorkFileSession(grant, path, now) { Sample = entry });
    }

    public async Task<bool> Handle(MarkProjectServed request, CancellationToken ct) =>
        await store.ServedAsync(request.LaunchId, clock.GetUtcNow(), ct);

    public async Task Handle(MarkWorkServed request, CancellationToken ct)
    {
        await store.MarkWorkServedAsync(request.LaunchId, clock.GetUtcNow(), ct);
    }

    public async Task<PreviewWin?> Handle(WinInWork request, CancellationToken ct)
    {
        // A successful page delivery has already been metered. A win delivers no further work bytes.
        var read = await access.ReadAsync(request.WorkId, request.Subject, false, ct);
        if (read.Work?.Access.Audience != WorkAudience.Public) return null;
        return await store.WinInWorkAsync(request.WorkId, request.Slug, request.LaunchId, request.Subject,
            clock.GetUtcNow(), ct);
    }

    public async Task<PreviewWin?> Handle(WinPreview request, CancellationToken ct)
    {
        var read = await access.ReadSampleAsync(request.WorkId, request.Subject, false, false, ct);
        if (read.Work?.Access.Audience != WorkAudience.Public) return null;
        return await store.WinAsync(request.WorkId, request.PreviewId, request.LaunchId, request.Subject,
            clock.GetUtcNow(), ct);
    }

    public async Task<PreviewProgress?> Handle(ReadPreviewProgress request, CancellationToken ct)
    {
        var read = await access.ReadSampleAsync(request.WorkId, request.Subject, false, false, ct);
        return read.Work?.Access.Audience == WorkAudience.Public
            ? await store.ProgressAsync(request.WorkId, request.Subject, ct) : null;
    }
}
