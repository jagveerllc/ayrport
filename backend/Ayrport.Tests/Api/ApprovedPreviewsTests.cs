using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

public sealed class ApprovedPreviewsTests
{
    [PostgresFact]
    public async Task Paid_preview_activation_shares_the_switch_transaction_and_rejects_retired_slots()
    {
        await using var people = await TeamPeople.CreateAsync();
        var workspace = people.Accounts.Team("studio", "artist");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var game = db.Games.Local.Single(g => g.Id == id);
        game.CreatorProduct = "ayrport";
        game.CreatorPrice = 500;
        game.CreatorSale = true;
        var release = db.GameReleases.Local.Single(r => r.Id == game.ActiveReleaseId);
        var profile = new ArtifactProfile("play", ["game"], [], [],
            [new("sail", "challenge", "Set sail", 20, "Leave the harbor")]);
        release.ArtifactJson = profile.ToJson();
        var package = new ProcessedPackage("index.html", release.Sha256,
            [new("previews/sail/index.html", 10, new string('b', 64))], 10);
        var declaration = new PackageDeclarations("game", [], null, profile).Samples.Single();
        var slot = ReleaseGameletRecord.From(release.Id, declaration, 0, package);
        db.Set<ReleaseGameletRecord>().Add(slot);
        await db.SaveChangesAsync();

        var store = new GameReleaseStore(db);
        Task<bool> Activate() => store.BindApprovedPreviewsAsync(id, release.Id, DateTimeOffset.UtcNow, default);
        await using (var failed = await db.Database.BeginTransactionAsync())
        {
            Assert.True(await Activate());
            Assert.Single(await db.Gamelets.ToListAsync());
            await failed.RollbackAsync();
        }
        db.ChangeTracker.Clear();
        Assert.False(await db.Gamelets.AnyAsync());
        Assert.False(await db.GameletRevisions.AnyAsync());
        await using (var publish = await db.Database.BeginTransactionAsync())
        {
            Assert.True(await Activate());
            await publish.CommitAsync();
        }
        var published = await db.Gamelets.SingleAsync();
        var approval = await db.GameletRevisions.SingleAsync();
        Assert.Equal(approval.Id, published.ActiveRevisionId);
        Assert.Equal(release.Id, approval.ReleaseId);
        Assert.Equal(slot.Sha256, approval.Sha256);
        published.ActiveRevisionId = null;
        published.RetiredAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        await using var retry = await db.Database.BeginTransactionAsync();
        Assert.False(await Activate());
        Assert.Null((await db.Gamelets.SingleAsync()).ActiveRevisionId);
    }
}
