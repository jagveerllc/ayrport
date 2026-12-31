using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

/// <summary>
/// A title's page and its card in lists: under which addresses, for whom, and what it says before a notice was agreed to.
/// </summary>
public sealed class TitlePagePostgresTests
{
    [PostgresFact]
    public async Task A_title_has_its_makers_handle_and_its_own_name_as_its_address_for_who_may_know_it()
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var makers = await MakersAsync(hosts, db);
        var other = hosts.Publisher();
        var work = await PlayableWorks.SeedAsync(db, makers, WorkAudience.Public);
        var ours = await PlayableWorks.SeedAsync(db, makers, WorkAudience.Team);
        await db.KnowAsync(hosts.Accounts.Personal("blocked"), "blocked", "blocked");
        await db.RelateAsync(makers, RelationKinds.Block, hosts.Accounts.Personal("blocked"));
        var (guest, member, blocked) = (hosts.People.Anonymous(), hosts.People.As("member"), hosts.People.As("blocked"));

        // Also under a handle that the maker had before, which is the maker's alone.
        var page = await guest.GetStringAsync($"/api/works/{work}");
        foreach (var handle in new[] { "tide-works", "Tide-Works", "tide" })
            Assert.Equal(page, await guest.GetStringAsync(Address(handle, work)));
        Assert.Equal("tide-works", JsonDocument.Parse(page).RootElement.GetProperty("maker").GetProperty("handle").GetString());
        Assert.Contains(ours.ToString(), await member.GetStringAsync(Address("tide", ours)));

        await db.KnowAsync(other, "publisher", "publisher");
        foreach (var nothing in new[]
        {
            Address("publisher", work), Address("nobody", work), "/api/makers/tide-works/works/nothing", Address("tide", ours)
        })
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(nothing)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await blocked.GetAsync(Address("tide-works", work))).StatusCode);

        await db.HideAsync(makers);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(Address("tide-works", work))).StatusCode);
        await db.HideAsync(makers, hidden: false);
        await db.Works.Where(w => w.Id == work).ExecuteUpdateAsync(set => set.SetProperty(w => w.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(Address("tide", work))).StatusCode);
    }

    [PostgresFact]
    public async Task A_mature_title_says_its_name_and_its_notes_until_someone_agrees_and_no_more_than_that_in_lists()
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var work = await PlayableWorks.SeedAsync(db, hosts.Publisher(), WorkAudience.Public, title: "Night",
            rating: new(ContentRating.ForAdults, ["violence"]), change: says => says with
            {
                Description = "SECRET", Cover = new("cover.png", "SECRET"), Changes = "SECRET", Color = "#112233",
                Translations = new Dictionary<string, WorkTranslation> { ["de"] = new("Nacht", "SECRET") },
                Display = new(HowTo: "SECRET"), Chapters = [new("one", "SECRET", "one.html")], Tags = ["secret"], Categories = ["secret"]
            });
        var cover = await CoverAsync(db, work);
        var player = hosts.People.As("player");
        var address = $"/api/works/{work}";

        await AssertNoticeAsync(address);
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync(cover)).StatusCode);
        Assert.Empty(await ListAsync("/api/works"));
        await AssertNoticeAsync("/api/works?includeMature=true");

        using var wrong = await player.PostAsJsonAsync($"{address}/acknowledge", new { notes = new[] { "other" } });
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
        using var agreed = await player.PostAsJsonAsync($"{address}/acknowledge", new { notes = new[] { "violence" } });
        Assert.Equal(HttpStatusCode.NoContent, agreed.StatusCode);
        var choice = Assert.Single(agreed.Headers.GetValues("Set-Cookie")).Split(';')[0];
        player.DefaultRequestHeaders.Add("Cookie", choice);

        var page = await player.GetFromJsonAsync<JsonElement>(address);
        Assert.False(page.GetProperty("requiresAcknowledgement").GetBoolean());
        Assert.Equal("SECRET", page.GetProperty("description").GetString());
        Assert.Equal("SECRET", page.GetProperty("file").GetProperty("display").GetProperty("howTo").GetString());
        // Never kept by a cache that others use.
        using var picture = await player.SendAsync(new(HttpMethod.Head, cover));
        Assert.Equal(HttpStatusCode.OK, picture.StatusCode);
        Assert.True(picture.Headers.CacheControl is { NoStore: true, Public: false });
        // A list doesn't know what was agreed to, and the choice is one person's.
        await AssertNoticeAsync("/api/works?includeMature=true");
        var someone = hosts.People.As("someone");
        someone.DefaultRequestHeaders.Add("Cookie", choice);
        Assert.DoesNotContain("SECRET", await someone.GetStringAsync(address));

        async Task<JsonElement[]> ListAsync(string list) =>
            [.. (await player.GetFromJsonAsync<JsonElement>(list)).GetProperty("items").EnumerateArray()];

        async Task AssertNoticeAsync(string from)
        {
            var card = from == address ? await player.GetFromJsonAsync<JsonElement>(from) : Assert.Single(await ListAsync(from));
            Assert.Equal("Night", card.GetProperty("title").GetString());
            Assert.True(card.GetProperty("requiresAcknowledgement").GetBoolean());
            Assert.Equal("violence", Assert.Single(card.GetProperty("content").GetProperty("notes").EnumerateArray()).GetString());
            Assert.DoesNotContain("secret", card.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Mara Example", card.GetRawText());
            Assert.DoesNotContain("/media/", card.GetRawText());
        }
    }

    [PostgresTheory]
    [InlineData(WorkAudience.Public, true, true)]
    [InlineData(WorkAudience.Unlisted, true, false)]
    [InlineData(WorkAudience.Team, false, false)]
    public async Task A_cover_is_sent_to_who_may_open_the_title_and_kept_by_shared_caches_only_when_it_is_public(
        WorkAudience audience, bool forGuests, bool shared)
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var work = await PlayableWorks.SeedAsync(db, await MakersAsync(hosts, db), audience);
        var cover = await CoverAsync(db, work);
        var (guest, member) = (hosts.People.Anonymous(), hosts.People.As("member"));

        using var picture = await member.SendAsync(new(HttpMethod.Head, cover));
        Assert.Equal(HttpStatusCode.OK, picture.StatusCode);
        Assert.Equal("image/webp", picture.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", Assert.Single(picture.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal(shared ? "public, max-age=300" : "no-store, private", picture.Headers.CacheControl?.ToString());
        using var seen = await guest.SendAsync(new(HttpMethod.Head, cover));
        Assert.Equal(forGuests ? HttpStatusCode.OK : HttpStatusCode.NotFound, seen.StatusCode);

        await db.Works.Where(w => w.Id == work).ExecuteUpdateAsync(set => set.SetProperty(w => w.IsPublished, false));
        using var gone = await guest.SendAsync(new(HttpMethod.Head, cover));
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.True(gone.Headers.CacheControl?.NoStore);
    }

    /// <summary>The address of its cover in a size that is sent.</summary>
    private static async Task<string> CoverAsync(AyrportDbContext db, Guid work)
    {
        var id = await PlayableWorks.PictureAsync(db, work);
        db.WorkMediaRenditions.Add(new() { MediaId = id, Name = "preview",
            Width = 960, Height = 540, Bytes = 100, Sha256 = new string('e', 64) });
        await db.SaveChangesAsync();
        return $"/api/works/{work}/media/{id}/preview";
    }

    /// <summary>A Team with a member, whose handle was "tide" before.</summary>
    private static async Task<string> MakersAsync(WorkHosts hosts, AyrportDbContext db)
    {
        var team = hosts.Accounts.Team("works", "curator", ("member", WorkspaceRole.Viewer));
        hosts.Accounts.Publish(team);
        await db.KnowAsync(team, handle: "tide-works");
        await db.Set<Profile>().Where(p => p.Id == team).ExecuteUpdateAsync(set => set.SetProperty(p => p.OldHandles, ["tide"]));
        return team;
    }

    private static string Address(string handle, Guid work) => $"/api/makers/{handle}/works/game-{work:N}";
}
