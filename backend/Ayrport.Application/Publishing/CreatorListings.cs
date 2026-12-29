using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using Jagveer.Platform.Contracts.Problems;
using MediatR;

namespace Ayrport.Application.Publishing;

public sealed record ManageListing(string? Subject, Guid GameId, string Kind, string? Action = null,
    long? Amount = null, long Revision = 0, Guid? Version = null) : IRequest<CreatorListing?>;

public sealed class ManageListingHandler(IStudioGameStore games, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements rights, GameReadService access, TimeProvider clock, FoundingCatalogOptions founding,
    CreatorMarket market, StoryOptions stories, CatalogOptions catalog) : IRequestHandler<ManageListing, CreatorListing?>
{
    public async Task<CreatorListing?> Handle(ManageListing request, CancellationToken ct)
    {
        if (!market.Enabled(request.GameId) || request.Subject is not { } subject ||
            request.Kind is not ("sale" or "tip") ||
            await games.FindAsync(request.GameId, false, ct) is not { ActiveReleaseId: { } release } game ||
            game.CreatorProduct is not null && game.CreatorProduct != market.Product ||
            !founding.Allows(subject, game.WorkspaceId) ||
            await memberships.GetAsync(game.WorkspaceId, subject, ct) is not { Role: WorkspaceRole.Owner } owner ||
            owner.WorkspaceId != game.WorkspaceId || owner.Subject != subject) return null;

        if (request.Action is not (null or "submit" or "price" or "publish" or "pause" or "resume") ||
            request.Action is "submit" or "price" && request.Amount is not > 0)
            throw new RuleException(400, "Choose a listing action and a positive amount in cents.");
        if (request.Action != null && request.Version != release)
            throw new RuleException(409, "The release changed. Reload the title before updating this offer.");

        var sale = request.Kind == "sale";
        // An owner may still inspect or pause an offer after losing publishing rights.
        string? issue = null;
        if (request.Action != "pause")
        {
            var grant = await rights.GetAsync(game.WorkspaceId, ct);
            if (GameAccess.CanPublish(game.WorkspaceId, subject, owner, grant, clock.GetUtcNow()) != AccessDecision.Allowed ||
                game is not { IsHidden: false, Audience: GameAudience.Public } ||
                !game.IsPublished && request.Action is "publish" or "resume" ||
                !catalog.Discoverable(game.Kind, stories) || !market.CanDeliver(game.Kind) ||
                (game.IsPublished ? (await access.ReadNoticeAsync(game.Id, null, ct)).Game
                    : (await access.ReadAsync(game.Id, subject, preview: true, cancellationToken: ct)).Game) is null ||
                await access.PlayReturnsAtAsync(grant, null, ct) is not null)
                issue = "Choose a validated title with a public audience, an active workspace and available delivery.";
            else if (game.Title.Length > 120)
                issue = "Shorten this title to 120 characters before listing it.";
            else if (sale)
                issue = await market.Bindings.SampleIssueAsync(game.Id, release, game.Kind, live: game.IsPublished, ct);
            if (issue is not null && request.Action is not null) throw new RuleException(400, issue);
        }

        if (request.Action is "publish" or "resume")
        {
            if (await market.Bindings.WaitingAsync(game.Id, ct))
                throw new RuleException(409, "A previous offer is still closing. Try again shortly.");
            var status = await market.SendAsync(game, subject, request.Kind, null, null, 0, ct);
            if (status.State != (request.Action == "publish" ? "approved" : "paused") ||
                status.Revision != request.Revision || status.Version != release.ToString() ||
                status.Label != game.Title ||
                !await market.Bindings.BindAsync(game, market.Product, sale, ct))
                throw new RuleException(409, "The title or its approved offer changed. Reload before publishing.");
            // Commit the binding before the remote action. A lost response can close sales, never unlock the title.
        }
        var response = await market.SendAsync(game, subject, request.Kind, request.Action, request.Amount, request.Revision, ct);
        // A draft can enter review without a free public release. A status refresh
        // reconciles a lost response for this same owner, release and pending sale.
        var bindDraft = sale && !game.CreatorSale && !game.IsPublished && issue is null &&
            request.Action is null or "submit" && response.State is "pending" or "approved" &&
            response.Label == game.Title && response.Version == release.ToString();
        if (bindDraft && !await market.Bindings.BindAsync(game, market.Product, true, ct))
            throw new RuleException(409, "The draft changed. Check its listing before publishing.");
        return response with
        {
            SampleIssue = issue,
            SaleBound = game.CreatorSale || bindDraft || sale && request.Action is "publish" or "resume"
        };
    }
}
