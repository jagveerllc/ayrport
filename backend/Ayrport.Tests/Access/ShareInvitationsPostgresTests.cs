using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ayrport.Application.Common;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using static Ayrport.Tests.TestSupport.TeamPeople;

namespace Ayrport.Tests.Access;

/// <summary>
/// People shares and share invitations, against PostgreSQL. An email share is always an invitation
/// link, so an editor can't tell whether an address has an account or learn its subject; the link's token is
/// single-use, expires, can be withdrawn, and works only for the verified address it was sent to.
/// </summary>
public sealed class ShareInvitationsPostgresTests
{
    private static string People(string workspace, Guid game) => $"/api/workspaces/{workspace}/games/{game}/people";

    private static async Task<(TeamPeople People, HttpClient Owner, string Workspace, Guid Game)> SetUpAsync(
        GameAudience audience = GameAudience.People)
    {
        var people = await TeamPeople.CreateAsync();
        var owner = people.As("owner-1", "owner@example.com", name: "Olive Owner");
        var workspace = await PlayableGames.PersonalAsync(owner);
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var game = await PlayableGames.SeedAsync(db, workspace, audience, title: "Rocket Run");
        return (people, owner, workspace, game);
    }

    private static async Task<JsonElement> CreateInvitationAsync(HttpClient editor, string workspace, Guid game,
        string email, DateTimeOffset? expiresAt = null)
    {
        var response = await editor.PostAsJsonAsync($"{People(workspace, game)}/invitations", new { email, expiresAt });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<HttpResponseMessage> AcceptShareAsync(HttpClient client, JsonElement invitation,
        string? token) =>
        client.PostAsJsonAsync($"/api/share-invitations/{invitation.GetProperty("id").GetString()}/accept",
            new { token });

    [PostgresFact]
    public async Task An_email_share_answers_alike_for_known_and_unknown_addresses_and_never_shows_a_subject()
    {
        var (people, owner, workspace, game) = await SetUpAsync();
        await using var _ = people;
        // friend has an account (signed in before, verified address); nobody@ has none.
        var friend = people.As("friend-sub", "friend@example.com");
        await friend.GetAsync("/api/workspaces");

        var known = await owner.PostAsJsonAsync($"{People(workspace, game)}/invitations",
            new { email = "Friend@Example.com" });
        var unknown = await owner.PostAsJsonAsync($"{People(workspace, game)}/invitations",
            new { email = "nobody@example.com" });

        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.Created), (known.StatusCode, unknown.StatusCode));
        var a = await known.Content.ReadFromJsonAsync<JsonElement>();
        var b = await unknown.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(Shape(a), Shape(b));
        Assert.Equal(["accessExpiresAt", "createdAt", "email", "emailed", "expiresAt", "id", "invitedBy", "link", "status", "token"],
            Shape(a));
        Assert.Equal(("friend@example.com", "Pending"), (a.GetProperty("email").GetString(),
            a.GetProperty("status").GetString()));
        Assert.DoesNotContain("friend-sub", await known.Content.ReadAsStringAsync());
        var link = new Uri(a.GetProperty("link").GetString()!);
        Assert.Equal(($"/shares/{a.GetProperty("id").GetString()}", $"#token={a.GetProperty("token").GetString()}"),
            (link.AbsolutePath, link.Fragment));
        // Accounts emails the same link to either address, in the words it has for every app.
        Assert.True(a.GetProperty("emailed").GetBoolean());
        Assert.Equal(new[] { a, b }.Select(i => (Text(i, "email"), Text(i, "link"), (string?)"Rocket Run", (string?)"owner-1")),
            people.Accounts.Emails.Select(e => (Text(e.Body, "address"), Text(e.Body, "url"), Text(e.Body, "title"), Text(e.Body, "fromSub"))));
        // Nothing was granted yet: both are pending invitations, listed alike.
        Assert.Empty(await owner.GetFromJsonAsync<JsonElement[]>(People(workspace, game)) ?? []);
        var pending = await owner.GetFromJsonAsync<JsonElement[]>($"{People(workspace, game)}/invitations") ?? [];
        Assert.Equal(["friend@example.com", "nobody@example.com"],
            pending.Select(p => p.GetProperty("email").GetString()!).Order().ToArray());
        Assert.All(pending, p => Assert.False(p.TryGetProperty("token", out JsonElement _)));
    }

    private static string[] Shape(JsonElement value) =>
        value.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    private static string? Text(JsonElement value, string name) => value.GetProperty(name).GetString();

    [PostgresFact]
    public async Task A_share_invitation_is_a_single_use_link_for_that_verified_address()
    {
        var (people, owner, workspace, game) = await SetUpAsync();
        await using var _ = people;
        var until = DateTimeOffset.UtcNow.AddDays(30);
        var invitation = await CreateInvitationAsync(owner, workspace, game, "ada@example.com", until);
        var token = invitation.GetProperty("token").GetString()!;
        await using (var db = people.Db())
        {
            var row = await db.GameShareInvitations.AsNoTracking().SingleAsync();
            Assert.Equal(SecretTokens.Hash(token), row.TokenHash);
            Assert.DoesNotContain(token, JsonSerializer.Serialize(row));
        }

        var ada = people.As("ada-sub", "ADA@example.com");
        var stranger = people.As("stranger-sub", "stranger@example.com");
        var unverified = people.As("unverified-sub", "ada@example.com", emailVerified: false);
        Assert.Equal(HttpStatusCode.NotFound, (await ada.GetAsync($"/api/games/{game}")).StatusCode);

        // The recipient sees it; nobody else does.
        var listed = Assert.Single(await ada.GetFromJsonAsync<JsonElement[]>("/api/share-invitations") ?? []);
        Assert.Equal((game.ToString(), "Rocket Run", "Olive Owner"), (listed.GetProperty("gameId").GetString(),
            listed.GetProperty("gameTitle").GetString(), listed.GetProperty("invitedBy").GetString()));
        Assert.Empty(await stranger.GetFromJsonAsync<JsonElement[]>("/api/share-invitations") ?? []);
        Assert.Empty(await unverified.GetFromJsonAsync<JsonElement[]>("/api/share-invitations") ?? []);

        // Least disclosure first: a wrong token, or someone else without one, is a plain 404.
        await AssertProblemAsync(await AcceptShareAsync(ada, invitation, SecretTokens.Create("")),
            HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await AcceptShareAsync(stranger, invitation, null), HttpStatusCode.NotFound,
            "not-found");
        await AssertProblemAsync(await AcceptShareAsync(stranger, invitation, token), HttpStatusCode.Forbidden,
            "invitation-recipient-mismatch");
        await AssertProblemAsync(await AcceptShareAsync(unverified, invitation, token), HttpStatusCode.Forbidden,
            "email-not-verified");
        await AssertProblemAsync(await AcceptShareAsync(ada, invitation, null), HttpStatusCode.Forbidden,
            "invitation-link-required");

        var accepted = await AcceptShareAsync(ada, invitation, token);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var grant = await accepted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(game.ToString(), grant.GetProperty("gameId").GetString());
        Assert.Equal(until, grant.GetProperty("expiresAt").GetDateTimeOffset(), TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, (await ada.GetAsync($"/api/games/{game}")).StatusCode);
        await AssertProblemAsync(await AcceptShareAsync(ada, invitation, token), HttpStatusCode.Conflict,
            "invitation-answered");
        Assert.Empty(await ada.GetFromJsonAsync<JsonElement[]>("/api/share-invitations") ?? []);

        // It stays listed for the person it was shared with, and for nobody else, while the game is online.
        var mine = Assert.Single(await ada.GetFromJsonAsync<JsonElement[]>("/api/me/shares") ?? []);
        Assert.Equal((game.ToString(), "Rocket Run", "Olive Owner", "game"), (mine.GetProperty("gameId").GetString(),
            mine.GetProperty("gameTitle").GetString(), mine.GetProperty("sharedBy").GetString(),
            mine.GetProperty("kind").GetString()));
        Assert.Equal(until, mine.GetProperty("expiresAt").GetDateTimeOffset(), TimeSpan.FromSeconds(1));
        Assert.Empty(await stranger.GetFromJsonAsync<JsonElement[]>("/api/me/shares") ?? []);
        await using (var db = people.Db())
        {
            await db.Games.ExecuteUpdateAsync(s => s.SetProperty(g => g.IsPublished, false));
            Assert.Empty(await ada.GetFromJsonAsync<JsonElement[]>("/api/me/shares") ?? []);
            await db.Games.ExecuteUpdateAsync(s => s.SetProperty(g => g.IsPublished, true));
        }

        // The editor sees an email share, by an opaque id, never the subject; revoking it ends access at once.
        var shares = await owner.GetFromJsonAsync<JsonElement[]>(People(workspace, game)) ?? [];
        var share = Assert.Single(shares);
        Assert.Equal("ada@example.com", share.GetProperty("email").GetString());
        Assert.Equal(["email", "expiresAt", "id"], Shape(share));
        Assert.DoesNotContain("ada-sub", JsonSerializer.Serialize(shares));
        var revoked = await owner.DeleteAsync($"{People(workspace, game)}/{share.GetProperty("id").GetString()}");
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ada.GetAsync($"/api/games/{game}")).StatusCode);
        Assert.Empty(await ada.GetFromJsonAsync<JsonElement[]>("/api/me/shares") ?? []);
        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.DeleteAsync($"{People(workspace, game)}/{share.GetProperty("id").GetString()}")).StatusCode);
    }

    [PostgresFact]
    public async Task An_invitation_that_could_not_be_emailed_says_so_and_works_by_its_link()
    {
        var (people, owner, workspace, game) = await SetUpAsync();
        await using var _ = people;
        foreach (var (status, address) in new[] { ("skipped", "ada@example.com"), (null, "bob@example.com") })
        {
            people.Accounts.EmailStatus = status;
            var invitation = await CreateInvitationAsync(owner, workspace, game, address);
            Assert.False(invitation.GetProperty("emailed").GetBoolean());
            (await AcceptShareAsync(people.As(address, address), invitation, invitation.GetProperty("token").GetString()))
                .EnsureSuccessStatusCode();
        }
    }

    [PostgresFact]
    public async Task Withdrawn_expired_declined_and_duplicate_invitations_are_refused()
    {
        var (people, owner, workspace, game) = await SetUpAsync();
        await using var _ = people;
        var ada = people.As("ada-sub", "ada@example.com");

        var first = await CreateInvitationAsync(owner, workspace, game, "ada@example.com");
        await AssertProblemAsync(await owner.PostAsJsonAsync($"{People(workspace, game)}/invitations",
            new { email = "ADA@example.com" }), HttpStatusCode.Conflict, "invitation-pending");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(
            $"{People(workspace, game)}/invitations/{first.GetProperty("id").GetString()}")).StatusCode);
        await AssertProblemAsync(await AcceptShareAsync(ada, first, first.GetProperty("token").GetString()),
            HttpStatusCode.Gone, "invitation-revoked");
        await AssertProblemAsync(await owner.DeleteAsync(
                $"{People(workspace, game)}/invitations/{first.GetProperty("id").GetString()}"),
            HttpStatusCode.NotFound, "not-found");

        // Past its seven days it is refused, and a new invitation to the same address retires it.
        var second = await CreateInvitationAsync(owner, workspace, game, "ada@example.com");
        await using (var db = people.Db())
            await db.GameShareInvitations.Where(i => i.Id == second.GetProperty("id").GetGuid())
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        await AssertProblemAsync(await AcceptShareAsync(ada, second, second.GetProperty("token").GetString()),
            HttpStatusCode.Gone, "invitation-expired");
        Assert.Empty(await owner.GetFromJsonAsync<JsonElement[]>($"{People(workspace, game)}/invitations") ?? []);
        var third = await CreateInvitationAsync(owner, workspace, game, "ada@example.com");

        // Declining needs no token; the link is then used up.
        Assert.Equal(HttpStatusCode.NoContent, (await ada.PostAsJsonAsync(
            $"/api/share-invitations/{third.GetProperty("id").GetString()}/decline", new { token = (string?)null }))
            .StatusCode);
        await AssertProblemAsync(await AcceptShareAsync(ada, third, third.GetProperty("token").GetString()),
            HttpStatusCode.Conflict, "invitation-answered");
        Assert.Equal(HttpStatusCode.NotFound, (await ada.GetAsync($"/api/games/{game}")).StatusCode);
        await using (var db = people.Db())
            Assert.Equal(["Declined", "Expired", "Revoked"], (await db.GameShareInvitations.AsNoTracking()
                .Select(i => i.Status).ToListAsync()).Select(s => s.ToString()).Order().ToArray());
    }

    [PostgresFact]
    public async Task Whoever_an_expired_invitation_was_for_asks_for_a_new_one_and_an_editor_renews_it()
    {
        var (people, owner, workspace, game) = await SetUpAsync();
        await using var _ = people;
        var ada = people.As("ada-sub", "ada@example.com");
        var invitation = await CreateInvitationAsync(owner, workspace, game, "ada@example.com");
        var id = invitation.GetProperty("id").GetGuid();
        async Task Ends(DateTimeOffset at)
        {
            await using var db = people.Db();
            await db.GameShareInvitations.Where(i => i.Id == id)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.ExpiresAt, at));
        }
        Task<HttpResponseMessage> Ask(HttpClient person) => person.PostAsync($"/api/share-invitations/{id}/ask", null);
        async Task<JsonElement[]> Listed(HttpClient client, string path) =>
            await client.GetFromJsonAsync<JsonElement[]>(path) ?? [];
        var open = $"{People(workspace, game)}/invitations";

        // One that still works needs no new one.
        Assert.Equal(HttpStatusCode.NoContent, (await Ask(ada)).StatusCode);
        Assert.Equal(JsonValueKind.Null, Assert.Single(await Listed(owner, open)).GetProperty("askedAt").ValueKind);

        await Ends(DateTimeOffset.UtcNow.AddDays(-1));
        var received = Assert.Single(await Listed(ada, "/api/share-invitations"));
        Assert.Equal("Expired", received.GetProperty("status").GetString());
        Assert.Empty(await Listed(owner, open));
        // Nobody else can ask for it, and nobody has asked yet.
        await AssertProblemAsync(await Ask(people.As("eve-sub", "eve@example.com")), HttpStatusCode.NotFound, "not-found");
        Assert.Empty(await Notified());

        // Asking twice tells the editors once.
        Assert.Equal(HttpStatusCode.NoContent, (await Ask(ada)).StatusCode);
        var asked = Assert.Single(await Listed(owner, open)).GetProperty("askedAt").GetDateTimeOffset();
        Assert.Equal(HttpStatusCode.NoContent, (await Ask(ada)).StatusCode);
        var shown = Assert.Single(await Listed(owner, open));
        Assert.Equal(("Expired", asked), (shown.GetProperty("status").GetString(), shown.GetProperty("askedAt").GetDateTimeOffset()));
        Assert.Equal(asked, Assert.Single(await Listed(ada, "/api/share-invitations")).GetProperty("askedAt").GetDateTimeOffset());
        Assert.Equal("ada@example.com asks for a new invitation to Rocket Run",
            Assert.Single(await Notified()).GetProperty("text").GetString());

        // The link that was sent works again.
        await AssertProblemAsync(await ada.PostAsync($"{open}/{id}/renew", null), HttpStatusCode.NotFound, "not-found");
        var renewed = await owner.PostAsync($"{open}/{id}/renew", null);
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        var view = await renewed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("Pending", JsonValueKind.Null), (view.GetProperty("status").GetString(), view.GetProperty("askedAt").ValueKind));
        Assert.InRange(view.GetProperty("expiresAt").GetDateTimeOffset(), DateTimeOffset.UtcNow.AddDays(6), DateTimeOffset.UtcNow.AddDays(7));
        Assert.Empty(await Notified());
        Assert.Equal(HttpStatusCode.OK,
            (await AcceptShareAsync(ada, invitation, invitation.GetProperty("token").GetString())).StatusCode);
        await AssertProblemAsync(await Ask(ada), HttpStatusCode.Conflict, "invitation-answered");
        await AssertProblemAsync(await owner.PostAsync($"{open}/{id}/renew", null), HttpStatusCode.NotFound, "not-found");

        async Task<JsonElement[]> Notified() =>
            [.. (await owner.GetFromJsonAsync<JsonElement>("/api/notifications?kind=invitation-asked"))
                .GetProperty("items").EnumerateArray()];
    }

    [PostgresFact]
    public async Task An_expired_invitation_is_shown_for_a_month_and_isnt_renewed_past_the_limit_the_plan_or_its_own_end()
    {
        var (people, owner, workspace, game) = await SetUpAsync();
        await using var _ = people;
        var ada = people.As("ada-sub", "ada@example.com");
        var id = (await CreateInvitationAsync(owner, workspace, game, "ada@example.com")).GetProperty("id").GetGuid();
        async Task Set(DateTimeOffset expiresAt, DateTimeOffset? accessExpiresAt = null)
        {
            await using var db = people.Db();
            await db.GameShareInvitations.Where(i => i.Id == id).ExecuteUpdateAsync(set => set
                .SetProperty(i => i.ExpiresAt, expiresAt).SetProperty(i => i.AccessExpiresAt, accessExpiresAt));
        }
        Task<HttpResponseMessage> Renew() => owner.PostAsync($"{People(workspace, game)}/invitations/{id}/renew", null);

        await Set(DateTimeOffset.UtcNow.AddDays(-31));
        Assert.Empty(await ada.GetFromJsonAsync<JsonElement[]>("/api/share-invitations") ?? []);

        await Set(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddHours(-1));
        await AssertProblemAsync(await Renew(), HttpStatusCode.BadRequest, "invalid-request");
        await Set(DateTimeOffset.UtcNow.AddDays(-1));

        await using (var db = people.Db())
        {
            db.GamePlayGrants.AddRange(Enumerable.Range(0, 100).Select(index => new GamePlayGrantRecord
            {
                Id = Guid.NewGuid(), GameId = game, Subject = $"player-{index}", Email = $"p{index}@example.com"
            }));
            await db.SaveChangesAsync();
        }
        await AssertProblemAsync(await Renew(), HttpStatusCode.Conflict, "share-limit-reached");
        people.Accounts.Publishing(workspace, p => p with { CanPublish = false });
        await AssertProblemAsync(await Renew(), HttpStatusCode.PaymentRequired, "publishing-plan-required");
    }

    [PostgresFact]
    public async Task Only_editors_share_new_access_needs_publishing_and_pending_invitations_count_toward_the_limit()
    {
        var (people, owner, workspace, game) = await SetUpAsync();
        await using var _ = people;
        var outsider = people.As("outsider-sub", "outsider@example.com");
        await AssertProblemAsync(await outsider.GetAsync(People(workspace, game)), HttpStatusCode.NotFound,
            "not-found");
        await AssertProblemAsync(await outsider.PostAsJsonAsync($"{People(workspace, game)}/invitations",
            new { email = "x@example.com" }), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await owner.PostAsJsonAsync($"{People(workspace, game)}/invitations",
            new { email = "not an address" }), HttpStatusCode.BadRequest, "invalid-request");
        await AssertProblemAsync(await owner.PostAsJsonAsync($"{People(workspace, game)}/invitations",
            new { email = "x@example.com", expiresAt = DateTimeOffset.UtcNow.AddDays(-1) }),
            HttpStatusCode.BadRequest, "invalid-request");

        var pendingInvitation = await CreateInvitationAsync(owner, workspace, game, "pending@example.com");

        await using (var db = people.Db())
        {
            for (var index = 0; index < 99; index++)
                db.GamePlayGrants.Add(new GamePlayGrantRecord
                {
                    Id = Guid.NewGuid(), GameId = game, Subject = $"player-{index}", Email = $"p{index}@example.com"
                });
            await db.SaveChangesAsync();
        }
        // 99 grants and one pending invitation: the game is full.
        await AssertProblemAsync(await owner.PostAsJsonAsync($"{People(workspace, game)}/invitations",
            new { email = "one-more@example.com" }), HttpStatusCode.Conflict, "share-limit-reached");
        // Without publishing, nothing new is shared; withdrawing and revoking still work.
        people.Accounts.Publishing(workspace, p => p with { CanPublish = false });
        await AssertProblemAsync(await owner.PostAsJsonAsync($"{People(workspace, game)}/invitations",
            new { email = "later@example.com" }), HttpStatusCode.PaymentRequired, "publishing-plan-required");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(
            $"{People(workspace, game)}/invitations/{pendingInvitation.GetProperty("id").GetString()}")).StatusCode);
        var shares = await owner.GetFromJsonAsync<JsonElement[]>(People(workspace, game)) ?? [];
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(
            $"{People(workspace, game)}/{shares[0].GetProperty("id").GetString()}")).StatusCode);
    }

    [PostgresFact]
    public async Task Sharing_is_rate_limited_per_person()
    {
        var (people, owner, workspace, game) = await SetUpAsync();
        await using var _ = people;
        var statuses = new List<HttpStatusCode>();
        for (var index = 0; index < 21; index++)
            statuses.Add((await owner.PostAsJsonAsync($"{People(workspace, game)}/invitations",
                new { email = $"rate-{index}@example.com" })).StatusCode);
        Assert.All(statuses.Take(20), status => Assert.Equal(HttpStatusCode.Created, status));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[20]);
        // Someone else's bucket is their own.
        var other = people.As("other-1", "other@example.com");
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await other.PostAsJsonAsync(
            $"{People(workspace, game)}/invitations", new { email = "rate-x@example.com" })).StatusCode);
    }
}
