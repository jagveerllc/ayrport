using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Jagveer.Platform.Runtime.Ai;
using MediatR;

namespace Ayrport.Application.Asks;

/// <param name="Enabled">Whether the AI model helps with this title.</param>
/// <param name="Plays">Whether results are played before the person gets them. Without it they are only checked as files.</param>
/// <param name="Plan">What it costs with each model, for the draft as it is now. So are the others.</param>
/// <param name="Asks">What was asked before, the oldest first.</param>
/// <param name="Picture">What a picture costs. Null: there are none here. So are three <paramref name="Styles"/> and a <paramref name="Voice"/>.</param>
/// <param name="Voices">Who can read aloud.</param>
public sealed record AsksOfDraft(bool Enabled, bool Plays, IReadOnlyList<AskPrice> Plan, IReadOnlyList<AskPrice> Make, IReadOnlyList<AskPrice> Change,
    IReadOnlyList<PricedAsk> Asks, AskPrice? Picture = null, AskPrice? Styles = null, VoicePrice? Voice = null, IReadOnlyList<InventedVoice>? Voices = null);

/// <param name="CostUsd">What it was charged.</param>
public sealed record PricedAsk(Ask Ask, decimal CostUsd);

/// <param name="Changes">Whole files, before and after. Empty while the model works.</param>
public sealed record PricedAskDetails(Ask Ask, decimal CostUsd, IReadOnlyList<FileChange> Changes);

/// <summary><c>GET /api/workspaces/{workspaceId}/works/{workId}/draft/asks</c>. Null: the caller doesn't write the title.</summary>
public sealed record GetAsksQuery(string? Subject, string WorkspaceId, Guid WorkId) : IRequest<AsksOfDraft?>;

public sealed class GetAsksQueryHandler(DraftAccess access, IDraftStore drafts, IDraftFiles files, IAskStore asks, IWorkPlayer player, AiModels models, AskPrices prices,
    FoundingCatalogOptions founding) : IRequestHandler<GetAsksQuery, AsksOfDraft?>
{
    public async Task<AsksOfDraft?> Handle(GetAsksQuery request, CancellationToken cancellationToken)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken) is not { } title) return null;
        if (!models.Enabled || !founding.Allows(request.Subject, request.WorkspaceId) || !AskRules.Helps(title)) return new(false, false, [], [], [], []);
        var content = (await drafts.FindAsync(request.WorkId, cancellationToken))?.Draft?.Content;
        var project = content is { } draft && WorkProject.Valid(draft) ? new AskProject(draft) : null;
        var voice = files.Enabled ? prices.Voice() : null;
        return new(true, player.Plays, prices.Of(AskKind.Plan, project), prices.Of(AskKind.Make, project), prices.Of(AskKind.Change, project),
            [.. (await asks.ListAsync(request.WorkId, cancellationToken)).Select(ask => new PricedAsk(ask, prices.Usd(ask.Units)))],
            files.Enabled ? prices.Picture(styles: false) : null, files.Enabled ? prices.Picture(styles: true) : null, voice, voice is null ? null : AskMedia.Voices);
    }
}

/// <summary><c>GET /api/workspaces/{workspaceId}/works/{workId}/draft/asks/{askId}</c>.</summary>
public sealed record GetAskQuery(string? Subject, string WorkspaceId, Guid WorkId, Guid AskId) : IRequest<PricedAskDetails?>;

public sealed class GetAskQueryHandler(DraftAccess access, IAskStore asks, AskPrices prices) : IRequestHandler<GetAskQuery, PricedAskDetails?>
{
    public async Task<PricedAskDetails?> Handle(GetAskQuery request, CancellationToken cancellationToken) =>
        await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken) is not null &&
        await asks.FindAsync(request.WorkId, request.AskId, cancellationToken) is { } found
            ? new(found.Ask, prices.Usd(found.Ask.Units), found.Changes) : null;
}
