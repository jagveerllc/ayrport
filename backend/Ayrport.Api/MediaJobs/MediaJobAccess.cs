using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Application.Access;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.MediaJobs;

internal sealed class MediaLimit
{
    public int Requests { get; init; }
    public int Concurrent { get; init; }
    public long CostMicros { get; init; }

    public bool Allows(long maximum) => Requests > 0 && Concurrent > 0 && CostMicros >= maximum;
}

internal sealed class MediaJobOptions
{
    public bool Enabled { get; init; }
    public string? Endpoint { get; init; }
    public string? ApiKey { get; init; }
    public string? Model { get; init; }
    public string? Disclosure { get; init; }
    public string[] Workspaces { get; init; } = [];
    public long MaxCostMicros { get; init; }
    public MediaLimit Installation { get; init; } = new();
    public MediaLimit Workspace { get; init; } = new();
    public MediaLimit Person { get; init; } = new();

    public bool Configured => Enabled && MaxCostMicros is > 0 and <= 9007199254740991 &&
        Installation.Allows(MaxCostMicros) && Workspace.Allows(MaxCostMicros) && Person.Allows(MaxCostMicros) &&
        Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.UserInfo == "" && uri.Query == "" && uri.Fragment == "" &&
        !string.IsNullOrWhiteSpace(ApiKey) && !ApiKey.Any(char.IsControl) &&
        !string.IsNullOrWhiteSpace(Model) && Model.Length <= 200 && !Model.Any(char.IsControl) &&
        !string.IsNullOrWhiteSpace(Disclosure);

    // A new recipient, terms, model or price must require new consent, including across mixed replicas.
    public string Notice => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        new { Endpoint, Model, Disclosure, MaxCostMicros })));
}

internal sealed record MediaOffer(bool Enabled, string? Model, string? Disclosure, string? Notice, long MaxCostMicros)
{
    public static readonly MediaOffer Off = new(false, null, null, null, 0);
}

internal sealed record JobOwner(string Workspace, Guid Game, string Actor);

/// <summary>The web request and background worker check the same live rules, including after a wait.</summary>
internal sealed class MediaJobAccess(AyrportDbContext db, DraftAccess drafts, IDraftStore titles,
    FoundingCatalogOptions founding, IServiceProvider services, IWorkspaceEntitlements entitlements,
    IDeletedAccounts deleted, StudioMediaOptions studio, MediaJobOptions options, TimeProvider clock)
{
    public async Task<MediaOffer?> OfferAsync(JobOwner owner, CancellationToken ct)
    {
        var (workspace, gameId, actor) = owner;
        if (!studio.Enabled || await deleted.ContainsAsync(actor, ct) ||
            await drafts.OpenAsync(workspace, gameId, actor, ct) is not { } game) return null;
        if (!options.Configured || !options.Workspaces.Contains(workspace) || !founding.Allows(actor, workspace) ||
            game.IsHidden || game.Rating.Suitability != "general" ||
            // Text-only titles can still be publishable when media processing is disabled.
            !services.GetRequiredService<InstanceConfiguration>().Enabled("processing") ||
            !services.GetRequiredService<IOptions<ProcessingOptions>>().Value.PublishingAvailable ||
            !WebSettings.Read(services).Catalog.Publishable.Contains(game.Kind) ||
            await db.Set<Profile>().AnyAsync(p => p.Id == workspace && p.Hidden, ct)) return MediaOffer.Off;
        return new(true, options.Model, options.Disclosure, options.Notice, options.MaxCostMicros);
    }

    public async Task<PublishingEntitlement?> LockAsync(JobOwner owner, string notice, CancellationToken ct)
    {
        if (!await titles.LockAsync(owner.Workspace, owner.Game, ct) ||
            await entitlements.GetAsync(owner.Workspace, ct) is not { } grant || !grant.IsActiveAt(clock.GetUtcNow()) ||
            await OfferAsync(owner, ct) is not { Enabled: true } offer || offer.Notice != notice) return null;
        return grant;
    }
}
