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
/// A publisher deletes a game from the studio (<c>POST .../games/{id}/delete</c>), against PostgreSQL: only an Owner or
/// Admin, only with the slug as confirmation, never a hidden game; the game is taken down at once and for good, and
/// stops counting against the workspace's <c>games</c> limit.
/// </summary>
public sealed class GameDeletionPostgresTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient client, string workspace, Guid game,
        string? confirm) =>
        client.PostAsJsonAsync($"/api/workspaces/{workspace}/games/{game}/delete", new { confirm });

    [PostgresFact]
    public async Task An_owner_or_admin_deletes_a_game_with_its_slug_and_it_is_gone_for_good()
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

        Guid game, kept;
        string slug;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(team, limits: new() { ["games"] = 2 });
            game = await PlayableGames.SeedAsync(db, team, GameAudience.People, title: "Doomed");
            kept = await PlayableGames.SeedAsync(db, team, GameAudience.Team, title: "Kept");
            await db.Games.Where(g => g.Id == game).ExecuteUpdateAsync(set => set.SetProperty(g => g.FirstPublishedAt, Now));
            slug = await db.Games.Where(g => g.Id == game).Select(g => g.Slug).SingleAsync();
            db.GamePlayGrants.Add(new GamePlayGrantRecord { Id = Guid.NewGuid(), GameId = game, Subject = "player-1", Email = "player@example.com" });
            db.GameShareInvitations.Add(new GameShareInvitationRecord
            {
                Id = Guid.NewGuid(), GameId = game, Email = "friend@example.com", Status = InvitationStatus.Pending,
                TokenHash = new string('d', 64), InvitedBySubject = "owner-1", CreatedAt = Now,
                ExpiresAt = Now.AddDays(7)
            });
            db.GameUploads.Add(new GameUploadRecord
            {
                Id = Guid.NewGuid(), GameId = game, WorkspaceId = team, CreatedBySubject = "owner-1",
                Status = GameUploadStatus.Pending, ArchiveBytes = 10, ArchiveSha256 = new string('f', 64),
                ArchivePath = "uploads/x", CreatedAt = Now
            });
            db.GameSaves.Add(new GameSaveRecord
            {
                GameId = game, Subject = "player-1", Slot = "main", DataJson = "{}", Revision = Guid.NewGuid(),
                UpdatedAt = Now
            });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync($"/api/games/{game}")).StatusCode);
        // At the limit: a third game is refused.
        await AssertProblemAsync(await owner.PostAsJsonAsync($"/api/workspaces/{team}/games",
            new { slug = "third-game", title = "Third", description = "" }), HttpStatusCode.PaymentRequired,
            "quota-exceeded");

        await AssertProblemAsync(await DeleteAsync(stranger, team, game, slug), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await DeleteAsync(owner, team, Guid.NewGuid(), slug), HttpStatusCode.NotFound,
            "not-found");
        await AssertProblemAsync(await DeleteAsync(viewer, team, game, slug), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await DeleteAsync(member, team, game, slug), HttpStatusCode.Forbidden,
            "role-not-allowed");
        await AssertProblemAsync(await DeleteAsync(admin, team, game, null), HttpStatusCode.BadRequest,
            "confirmation-mismatch");
        await AssertProblemAsync(await DeleteAsync(admin, team, game, slug.ToUpperInvariant()),
            HttpStatusCode.BadRequest, "confirmation-mismatch");
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync($"/api/games/{game}")).StatusCode);

        var deleted = await DeleteAsync(admin, team, game, $" {slug} ");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        // Gone everywhere at once: players, the studio, its list and its usage.
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync($"/api/games/{game}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/workspaces/{team}/games/{game}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/workspaces/{team}/games/{game}/releases")).StatusCode);
        var listed = await owner.GetFromJsonAsync<ListPage<JsonElement>>($"/api/workspaces/{team}/games");
        Assert.Equal([kept.ToString()], listed!.Items.Select(g => g.GetProperty("id").GetString()!).ToArray());
        var usage = await owner.GetFromJsonAsync<JsonElement>($"/api/workspaces/{team}/usage");
        Assert.Equal(1, usage.GetProperty("games").GetInt32());
        await AssertProblemAsync(await DeleteAsync(owner, team, game, slug), HttpStatusCode.NotFound, "not-found");

        await using (var db = people.Db())
        {
            var row = await db.Games.AsNoTracking().SingleAsync(g => g.Id == game);
            Assert.NotNull(row.RetiredAt);
            Assert.False(row.IsPublished);
            Assert.Equal(GameAudience.Private, row.Audience);
            Assert.Null(row.ActiveReleaseId);
            Assert.Equal(slug, row.Slug);
            Assert.False(await db.GameReleases.AnyAsync(r => r.GameId == game && r.IsValidated));
            Assert.False(await db.GamePlayGrants.AnyAsync(g => g.GameId == game));
            Assert.False(await db.GameShareInvitations.AnyAsync(i => i.GameId == game));
            var upload = await db.GameUploads.SingleAsync(u => u.GameId == game);
            Assert.Equal((GameUploadStatus.Failed, "game-retired"), (upload.Status, upload.ErrorCode));
            // The player's save stays theirs.
            Assert.True(await db.GameSaves.AnyAsync(s => s.GameId == game && s.Subject == "player-1"));
            // The other game is untouched.
            Assert.Null((await db.Games.AsNoTracking().SingleAsync(g => g.Id == kept)).RetiredAt);
        }
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync("/api/me/saves")).StatusCode);

        // A deleted game no longer counts against the games limit; its slug stays taken.
        await AssertProblemAsync(await owner.PostAsJsonAsync($"/api/workspaces/{team}/games",
            new { slug, title = "Again", description = "" }), HttpStatusCode.Conflict, "game-slug-conflict");
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync($"/api/workspaces/{team}/games",
            new { slug = "third-game", title = "Third", description = "" })).StatusCode);
    }

    [PostgresFact]
    public async Task A_hidden_game_stays_and_a_lapsed_plan_still_deletes()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1", "pub@example.com");
        var workspace = await PlayableGames.PersonalAsync(publisher);
        Guid hidden, lapsed;
        string hiddenSlug, lapsedSlug;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            hidden = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
            lapsed = await PlayableGames.SeedAsync(db, workspace, GameAudience.Private, published: false);
            await db.Games.Where(g => g.Id == hidden).ExecuteUpdateAsync(set => set
                .SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow).SetProperty(g => g.IsPublished, false));
            people.Accounts.Publishing(workspace, p => p with { CanPublish = false });
            hiddenSlug = await db.Games.Where(g => g.Id == hidden).Select(g => g.Slug).SingleAsync();
            lapsedSlug = await db.Games.Where(g => g.Id == lapsed).Select(g => g.Slug).SingleAsync();
        }

        await AssertProblemAsync(await DeleteAsync(publisher, workspace, hidden, hiddenSlug),
            HttpStatusCode.Conflict, "title-hidden");
        Assert.Equal(HttpStatusCode.NoContent,
            (await DeleteAsync(publisher, workspace, lapsed, lapsedSlug)).StatusCode);

        await using (var db = people.Db())
        {
            Assert.Null((await db.Games.AsNoTracking().SingleAsync(g => g.Id == hidden)).RetiredAt);
            Assert.NotNull((await db.Games.AsNoTracking().SingleAsync(g => g.Id == lapsed)).RetiredAt);
        }
    }
}
