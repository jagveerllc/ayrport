using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Sharing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using static Ayrport.Tests.TestSupport.TeamPeople;

namespace Ayrport.Tests.Publishing;

/// <summary>
/// A publisher deletes a work from the studio (<c>POST .../works/{id}/delete</c>), against PostgreSQL: only an Owner or
/// Admin, only with the slug as confirmation, never a hidden work; the work is taken down at once and for good, and
/// stops counting against the workspace's <c>works</c> limit.
/// </summary>
public sealed class WorkDeletionPostgresTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient client, string workspace, Guid work,
        string? confirm) =>
        client.PostAsJsonAsync($"/api/workspaces/{workspace}/works/{work}/delete", new { confirm });

    [PostgresFact]
    public async Task An_owner_or_admin_deletes_a_work_with_its_slug_and_it_is_gone_for_good()
    {
        await using var people = await TeamPeople.CreateAsync();
        var owner = people.As("owner-1", "owner@example.com");
        var admin = people.As("admin-1", "admin@example.com");
        var member = people.As("member-1", "member@example.com");
        var viewer = people.As("viewer-1", "viewer@example.com");
        var stranger = people.As("stranger-1", "stranger@example.com");
        var player = people.As("player-1", "player@example.com");
        var team = people.Accounts.Team("deleting-team", "owner-1");
        people.Accounts.Join(team, "admin-1", WorkspaceRole.Admin);
        people.Accounts.Join(team, "member-1", WorkspaceRole.Member);
        people.Accounts.Join(team, "viewer-1", WorkspaceRole.Viewer);

        Guid work, kept;
        string slug;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(team, limits: new() { ["games"] = 2 });
            work = await PlayableWorks.SeedAsync(db, team, WorkAudience.People, title: "Doomed");
            kept = await PlayableWorks.SeedAsync(db, team, WorkAudience.Team, title: "Kept");
            await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(set => set.SetProperty(g => g.FirstPublishedAt, Now));
            slug = await db.Works.Where(g => g.Id == work).Select(g => g.Slug).SingleAsync();
            db.WorkPlayGrants.Add(new WorkPlayGrantRecord { Id = Guid.NewGuid(), WorkId = work, Subject = "player-1", Email = "player@example.com" });
            db.WorkShareInvitations.Add(new WorkShareInvitationRecord
            {
                Id = Guid.NewGuid(), WorkId = work, Email = "friend@example.com", Status = InvitationStatus.Pending,
                TokenHash = new string('d', 64), InvitedBySubject = "owner-1", CreatedAt = Now,
                ExpiresAt = Now.AddDays(7)
            });
            db.WorkUploads.Add(new WorkUploadRecord
            {
                Id = Guid.NewGuid(), WorkId = work, WorkspaceId = team, CreatedBySubject = "owner-1",
                Status = WorkUploadStatus.Pending, ArchiveBytes = 10, ArchiveSha256 = new string('f', 64),
                ArchivePath = "uploads/x", CreatedAt = Now
            });
            db.WorkSaves.Add(new WorkSaveRecord
            {
                WorkId = work, Subject = "player-1", Slot = "main", DataJson = "{}", Revision = 1, SavedBy = "1.0.0",
                UpdatedAt = Now
            });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync($"/api/works/{work}")).StatusCode);
        // At the limit: a third work is refused.
        await AssertProblemAsync(await owner.PostAsJsonAsync($"/api/workspaces/{team}/works",
            new { slug = "third-game", title = "Third", description = "" }), HttpStatusCode.PaymentRequired,
            "quota-exceeded");

        await AssertProblemAsync(await DeleteAsync(stranger, team, work, slug), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await DeleteAsync(owner, team, Guid.NewGuid(), slug), HttpStatusCode.NotFound,
            "not-found");
        await AssertProblemAsync(await DeleteAsync(viewer, team, work, slug), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await DeleteAsync(member, team, work, slug), HttpStatusCode.Forbidden,
            "role-not-allowed");
        await AssertProblemAsync(await DeleteAsync(admin, team, work, null), HttpStatusCode.BadRequest,
            "confirmation-mismatch");
        await AssertProblemAsync(await DeleteAsync(admin, team, work, slug.ToUpperInvariant()),
            HttpStatusCode.BadRequest, "confirmation-mismatch");
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync($"/api/works/{work}")).StatusCode);

        var deleted = await DeleteAsync(admin, team, work, $" {slug} ");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        // Gone everywhere at once: players, the studio, its list and its usage.
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync($"/api/works/{work}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/workspaces/{team}/works/{work}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/workspaces/{team}/works/{work}/releases")).StatusCode);
        var listed = await owner.GetFromJsonAsync<ListPage<JsonElement>>($"/api/workspaces/{team}/works");
        Assert.Equal([kept.ToString()], listed!.Items.Select(g => g.GetProperty("id").GetString()!).ToArray());
        var usage = await owner.GetFromJsonAsync<JsonElement>($"/api/workspaces/{team}/usage");
        Assert.Equal(1, usage.GetProperty("works").GetInt32());
        await AssertProblemAsync(await DeleteAsync(owner, team, work, slug), HttpStatusCode.NotFound, "not-found");

        await using (var db = people.Db())
        {
            var row = await db.Works.AsNoTracking().SingleAsync(g => g.Id == work);
            Assert.NotNull(row.RetiredAt);
            Assert.False(row.IsPublished);
            Assert.Equal(WorkAudience.Private, row.Audience);
            Assert.Null(row.ActiveReleaseId);
            Assert.Equal(slug, row.Slug);
            Assert.False(await db.WorkReleases.AnyAsync(r => r.WorkId == work && r.IsValidated));
            Assert.False(await db.WorkPlayGrants.AnyAsync(g => g.WorkId == work));
            Assert.False(await db.WorkShareInvitations.AnyAsync(i => i.WorkId == work));
            var upload = await db.WorkUploads.SingleAsync(u => u.WorkId == work);
            Assert.Equal((WorkUploadStatus.Failed, "work-retired"), (upload.Status, upload.ErrorCode));
            // The player's save stays theirs.
            Assert.True(await db.WorkSaves.AnyAsync(s => s.WorkId == work && s.Subject == "player-1"));
            // The other work is untouched.
            Assert.Null((await db.Works.AsNoTracking().SingleAsync(g => g.Id == kept)).RetiredAt);
        }
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync("/api/me/saves")).StatusCode);

        // A deleted work no longer counts against the works limit; its slug stays taken.
        await AssertProblemAsync(await owner.PostAsJsonAsync($"/api/workspaces/{team}/works",
            new { slug, title = "Again", description = "" }), HttpStatusCode.Conflict, "work-slug-conflict");
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync($"/api/workspaces/{team}/works",
            new { slug = "third-game", title = "Third", description = "" })).StatusCode);
    }

    [PostgresFact]
    public async Task A_hidden_work_stays_and_a_lapsed_plan_still_deletes()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1", "pub@example.com");
        var workspace = await PlayableWorks.PersonalAsync(publisher);
        Guid hidden, lapsed;
        string hiddenSlug, lapsedSlug;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            hidden = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
            lapsed = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Private, published: false);
            await db.Works.Where(g => g.Id == hidden).ExecuteUpdateAsync(set => set
                .SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow).SetProperty(g => g.IsPublished, false));
            people.Accounts.Publishing(workspace, p => p with { CanPublish = false });
            hiddenSlug = await db.Works.Where(g => g.Id == hidden).Select(g => g.Slug).SingleAsync();
            lapsedSlug = await db.Works.Where(g => g.Id == lapsed).Select(g => g.Slug).SingleAsync();
        }

        await AssertProblemAsync(await DeleteAsync(publisher, workspace, hidden, hiddenSlug),
            HttpStatusCode.Conflict, "title-hidden");
        Assert.Equal(HttpStatusCode.NoContent,
            (await DeleteAsync(publisher, workspace, lapsed, lapsedSlug)).StatusCode);

        await using (var db = people.Db())
        {
            Assert.Null((await db.Works.AsNoTracking().SingleAsync(g => g.Id == hidden)).RetiredAt);
            Assert.NotNull((await db.Works.AsNoTracking().SingleAsync(g => g.Id == lapsed)).RetiredAt);
        }
    }
}
