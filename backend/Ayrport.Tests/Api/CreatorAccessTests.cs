using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

public sealed partial class CreatorMarketPostgresTests
{
    /// <summary>What a work is for describes it. It opens nothing and closes nothing.</summary>
    [PostgresTheory]
    [InlineData("play", "game")]
    [InlineData("read", "poem")]
    [InlineData("view", "graphics")]
    [InlineData("listen", "music")]
    public async Task Access_follows_the_title_and_the_current_rights_whatever_the_work_is_for(string action, string category)
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("studio", "owner", ("member", WorkspaceRole.Member));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        const WorkAudience open = WorkAudience.Public;
        var id = await PlayableWorks.SeedAsync(db, workspace, open, change: says => says with { Action = action, Categories = [category] });
        var title = db.Works.Local.Single();
        var release = title.ActiveReleaseId!.Value;
        var seeded = db.WorkReleases.Local.Single();
        var (sha256, contents) = (seeded.Sha256, seeded.ContentsJson);
        var app = people.Host("buyer");
        async Task<WorkReadResult> Open(string? subject)
        {
            await db.SaveChangesAsync();
            await using var scope = app.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<WorkReadService>().ReadToPlayAsync(id, subject);
        }

        var first = await Open(null);
        Assert.Equal(AccessDecision.Allowed, first.Decision);
        Assert.Equal((action, category), (first.Work!.Action, Assert.Single(first.Work.Categories)));
        title.Audience = WorkAudience.Team;
        Assert.Equal(AccessDecision.NotFound, (await Open("buyer")).Decision);
        Assert.Equal(AccessDecision.Allowed, (await Open("member")).Decision);

        title.Audience = open;
        // Existing grants remain meaningful even when new sales would require additional previews.
        title.CreatorProduct = "ayrport";
        title.CreatorSale = true;
        title.CreatorPrice = 300;
        var guest = await Open(null);
        Assert.Null(guest.Work);
        Assert.Equal(AccessDecision.NotFound, guest.Decision);
        Assert.NotNull(guest.Unbought);
        var resource = $"title-{id:N}";
        bought.Add(resource);
        var licensed = await Open("buyer");
        Assert.Equal(AccessDecision.Allowed, licensed.Decision);
        Assert.Equal(release, licensed.Work!.Binding!.Version);
        Assert.Equal(resource, calls[^1].Body.GetProperty("resource").GetString());

        var reads = calls.Count;
        title.HiddenAt = DateTimeOffset.UtcNow;
        Assert.Equal(AccessDecision.NotFound, (await Open("buyer")).Decision);
        title.HiddenAt = null;
        title.IsPublished = false;
        Assert.Equal(AccessDecision.TitleOffline, (await Open("buyer")).Decision);
        title.IsPublished = true;
        people.Accounts.Publishing(workspace, grant => grant with { Suspended = true });
        Assert.Equal(AccessDecision.TitleOffline, (await Open("buyer")).Decision);
        Assert.Equal(reads, calls.Count);

        people.Accounts.Publish(workspace);
        Assert.Equal(release, (await Open("buyer")).Work!.Binding!.Version);
        bought.Remove(resource);
        var revoked = await Open("buyer");
        Assert.Null(revoked.Work);
        Assert.Equal(AccessDecision.NotFound, revoked.Decision);
        Assert.NotNull(revoked.Unbought);

        var current = await db.WorkReleases.AsNoTracking().SingleAsync(r => r.WorkId == id);
        Assert.Equal(release, current.Id);
        Assert.Equal((sha256, contents), (current.Sha256, current.ContentsJson));
        Assert.True(current.IsValidated);
    }
}
