using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Application.Access;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.MediaJobs;

internal sealed record JobOwner(string Workspace, Guid Game, string Actor);

internal sealed record MediaGrant(int? StorageLimit, MediaOffer Offer);

/// <summary>The web request and background worker check the same live rules, including after a wait.</summary>
internal sealed class MediaJobAccess(AyrportDbContext db, DraftAccess drafts, IDraftStore titles,
    FoundingCatalogOptions founding, IServiceProvider services, IWorkspaceEntitlements entitlements,
    IDeletedAccounts deleted, StudioMediaOptions studio, MediaJobOptions options, TimeProvider clock,
    ProviderBudget budget)
{
    public async Task<MediaOffers?> OfferAsync(JobOwner owner, CancellationToken ct)
    {
        var (workspace, gameId, actor) = owner;
        if (!studio.Enabled || await deleted.ContainsAsync(actor, ct) ||
            await drafts.OpenAsync(workspace, gameId, actor, ct) is not { } game) return null;
        if (!options.Configured || !options.Workspaces.Contains(workspace) || !founding.Allows(actor, workspace) ||
            game.RemixCredit is not null || game.IsHidden || game.Rating.Suitability != "general" ||
            !services.GetRequiredService<InstanceConfiguration>().Enabled("processing") ||
            !services.GetRequiredService<IOptions<ProcessingOptions>>().Value.PublishingAvailable ||
            !WebSettings.Read(services).Catalog.Publishable.Contains(game.Kind) ||
            await db.Set<Profile>().AnyAsync(p => p.Id == workspace && p.Hidden, ct)) return MediaOffers.Off;
        return options.Offers(game.Kind, budget);
    }

    // A narration selection must still exist in the saved project. Keep only its digest once
    // dispatched. A changed script cannot authorize a stale reading to be sent or accepted.
    public async Task<bool> HasTranscriptAsync(JobOwner owner, string? digest, CancellationToken ct)
    {
        if (digest == null || (await titles.FindAsync(owner.Game, ct))?.Draft is not { } draft ||
            !ArtifactProject.Valid(draft.Content)) return false;
        foreach (var file in draft.Content.GetProperty("files").EnumerateArray())
        {
            var path = file.GetProperty("path").GetString()!;
            if (!(path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
                  path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) ||
                path.StartsWith("dist/", StringComparison.OrdinalIgnoreCase) ||
                !file.TryGetProperty("text", out var source)) continue;
            using var reader = new StringReader(source.GetString()!);
            while (reader.ReadLine() is { } line)
                if (line.Length is > 0 and <= 800 && MediaCharge.Hash(line) == digest) return true;
        }
        return false;
    }

    public async Task<MediaGrant?> LockAsync(JobOwner owner, string operation, string notice, CancellationToken ct)
    {
        if (!await titles.LockAsync(owner.Workspace, owner.Game, ct) ||
            await entitlements.GetAsync(owner.Workspace, ct) is not { } grant || !grant.IsActiveAt(clock.GetUtcNow()) ||
            (await OfferAsync(owner, ct))?.For(operation) is not { Enabled: true } offer || offer.Notice != notice) return null;
        return new(grant.Limit("retained_bytes_mb"), offer);
    }
}
