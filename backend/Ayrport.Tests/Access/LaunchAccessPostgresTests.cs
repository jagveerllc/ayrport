using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

/// <summary>
/// The one way to start a work, whole, at a chapter, at a preview or as its maker's test: a ticket that works once, a session at the
/// start's own address, and a check of the person's access with every request.
/// </summary>
public sealed class LaunchAccessPostgresTests
{
    private const string Html = "<html>game</html>";

    private static readonly (string, string, string)[] Files =
        [("index.html", "text/html", Html), ("two.html", "text/html", "two"), ("five/index.html", "text/html", "five")];

    private static WorkContents Says(WorkContents says) => says with
    {
        Chapters = [new("two", "Two", "two.html")], Previews = [TestVersions.Challenge() with { Files = ["five/index.html"] }]
    };

    [PostgresTheory]
    [InlineData("{}", "index.html")]
    [InlineData("""{"chapter":"two"}""", "two.html")]
    [InlineData("""{"preview":"five"}""", "five/index.html")]
    [InlineData("""{"test":true}""", "index.html")]
    public async Task A_ticket_works_once_within_a_minute_and_its_session_only_at_its_own_address(string body, string entry)
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var work = await hosts.SeedAsync(db, hosts.Publisher(), Files, Says);
        var app = hosts.People.As("publisher");
        var frame = hosts.People.Anonymous();
        var start = JsonSerializer.Deserialize<JsonElement>(body);

        var launch = await LaunchedWork.StartAsync(app, work, start);
        var other = await LaunchedWork.StartAsync(app, work, start);
        Assert.Equal(entry, launch.Entry);
        Assert.InRange(launch.ExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60));
        Assert.NotEqual(launch.Origin, other.Origin);

        // The first page says nothing about the work, and only the app can frame it.
        using var first = await frame.GetAsync(launch.Address);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.DoesNotContain(launch.Ticket, await first.Content.ReadAsStringAsync());
        Assert.Contains("frame-ancestors https://app.example.test", Assert.Single(first.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal(HttpStatusCode.NotFound, (await frame.GetAsync("/__ayr/open")).StatusCode);

        // At another start's address the ticket is nothing, and there it stays unused.
        await TeamPeople.AssertProblemAsync(await (launch with { Origin = other.Origin }).RedeemAsync(frame),
            HttpStatusCode.NotFound, "launch-expired");
        using var session = await launch.RedeemAsync(frame);
        Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);
        var cookie = Assert.Single(session.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("__Host-ayrport-work=", cookie);
        foreach (var rule in new[] { "httponly", "secure", "samesite=none", "partitioned", "path=/" })
            Assert.Contains(rule, cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", cookie, StringComparison.OrdinalIgnoreCase);
        cookie = cookie.Split(';')[0];
        await TeamPeople.AssertProblemAsync(await launch.RedeemAsync(frame), HttpStatusCode.NotFound, "launch-expired");

        Assert.Equal(HttpStatusCode.OK, await launch.StatusAsync(frame, entry, cookie));
        Assert.Equal(HttpStatusCode.NotFound, await launch.StatusAsync(frame, entry, cookie: null));
        Assert.Equal(HttpStatusCode.NotFound, await other.StatusAsync(frame, entry, cookie));
        Assert.Equal(HttpStatusCode.NotFound,
            await (launch with { Origin = "https://app.example.test" }).StatusAsync(frame, entry, cookie));

        await db.WorkLaunches.ExecuteUpdateAsync(set => set.SetProperty(l => l.TicketExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
        await TeamPeople.AssertProblemAsync(await other.RedeemAsync(frame), HttpStatusCode.NotFound, "launch-expired");
        // The minute is the ticket's. The session has its own time.
        Assert.Equal(HttpStatusCode.OK, await launch.StatusAsync(frame, entry, cookie));
        await db.WorkLaunches.ExecuteUpdateAsync(set => set.SetProperty(l => l.SessionExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
        Assert.Equal(HttpStatusCode.NotFound, await launch.StatusAsync(frame, entry, cookie));
    }

    public enum Loss
    {
        Hidden, Unpublished, AudienceChanged, GrantTaken, LeftTeam, PlanEnded, VersionDeleted, PublisherHidden, AccountsSilent
    }

    public static TheoryData<Loss, string> Losses()
    {
        var data = new TheoryData<Loss, string>();
        foreach (var loss in Enum.GetValues<Loss>())
            foreach (var body in new[] { "{}", """{"preview":"five"}""" })
                data.Add(loss, body);
        // What a maker's test depends on.
        data.Add(Loss.Hidden, """{"test":true}""");
        data.Add(Loss.LeftTeam, """{"test":true}""");
        data.Add(Loss.VersionDeleted, """{"test":true}""");
        data.Add(Loss.AccountsSilent, """{"test":true}""");
        return data;
    }

    [PostgresTheory]
    [MemberData(nameof(Losses))]
    public async Task Who_may_no_longer_play_gets_no_file_no_session_and_no_start(Loss loss, string body)
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var team = hosts.Accounts.Team("studio", "publisher", ("player", WorkspaceRole.Member));
        hosts.Accounts.Publish(team);
        var audience = loss switch
        {
            Loss.GrantTaken => WorkAudience.People,
            Loss.LeftTeam or Loss.AccountsSilent => WorkAudience.Team,
            _ => WorkAudience.Public
        };
        if (audience != WorkAudience.Team && !body.Contains("test")) hosts.Accounts.Leave(team, "player");
        var id = await hosts.SeedAsync(db, team, Files, Says, audience);
        if (audience == WorkAudience.People)
        {
            db.WorkPlayGrants.Add(new() { Id = Guid.NewGuid(), WorkId = id, Subject = "player", Email = "player@example.com" });
            await db.SaveChangesAsync();
        }
        var host = hosts.People.Host("player");
        var app = host.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        var start = JsonSerializer.Deserialize<JsonElement>(body);
        var open = await LaunchedWork.StartAsync(app, id, start);
        var unused = await LaunchedWork.StartAsync(app, id, start);
        var cookie = await open.OpenAsync(app);
        Assert.Equal(HttpStatusCode.OK, await open.StatusAsync(app, open.Entry, cookie));

        var works = db.Works.Where(w => w.Id == id);
        await (loss switch
        {
            Loss.Hidden => host.Services.DecideAsync("title", id, hidden: true),
            Loss.Unpublished => works.ExecuteUpdateAsync(set => set.SetProperty(w => w.IsPublished, false)),
            Loss.AudienceChanged => works.ExecuteUpdateAsync(set => set.SetProperty(w => w.Audience, WorkAudience.People)),
            Loss.GrantTaken => db.WorkPlayGrants.ExecuteDeleteAsync(),
            Loss.VersionDeleted => db.WorkReleases.ExecuteUpdateAsync(set => set.SetProperty(r => r.IsValidated, false)),
            Loss.PublisherHidden => db.HideAsync(team),
            _ => Task.CompletedTask
        });
        if (loss == Loss.LeftTeam) hosts.Accounts.Leave(team, "player");
        if (loss == Loss.PlanEnded) hosts.Accounts.Publish(team, paidThrough: DateTimeOffset.UtcNow);
        hosts.Accounts.Down = loss == Loss.AccountsSilent;

        var refused = loss == Loss.AccountsSilent ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NotFound;
        Assert.Equal(refused, await open.StatusAsync(app, open.Entry, cookie));
        using var redeemed = await unused.RedeemAsync(app);
        Assert.Equal(refused, redeemed.StatusCode);
        Assert.False(redeemed.Headers.Contains("Set-Cookie"));
        Assert.Equal(refused, (await LaunchedWork.AskAsync(app, id, start)).StatusCode);

        if (loss != Loss.Hidden) return;
        // What a moderator brings back plays as before.
        await host.Services.DecideAsync("title", id, hidden: false);
        Assert.Equal(HttpStatusCode.OK, await open.StatusAsync(app, open.Entry, cookie));
    }

    [PostgresFact]
    public async Task A_first_version_is_tested_by_its_editor_before_it_is_active_and_by_nobody_else()
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var id = await hosts.SeedAsync(db, hosts.Publisher(), Files, Says);
        var release = await db.WorkReleases.Select(r => r.Id).SingleAsync();
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.ActiveReleaseId, (Guid?)null)
            .SetProperty(w => w.IsPublished, false));
        var (editor, player, frame) = (hosts.People.As("publisher"), hosts.People.As("player"), hosts.People.Anonymous());

        Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync($"/api/works/{id}?preview=true")).StatusCode);
        foreach (var (body, text) in new (object, string)[]
        {
            (new { test = true, release }, Html), (new { test = true, release, chapter = "two" }, "two"),
            (new { test = true, release, preview = "five" }, "five")
        })
        {
            var launch = await LaunchedWork.StartAsync(editor, id, body);
            Assert.Equal(text, await launch.ReadAsync(frame, launch.Entry, await launch.OpenAsync(frame)));
            Assert.Equal(HttpStatusCode.NotFound, (await LaunchedWork.AskAsync(player, id, body)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await LaunchedWork.AskAsync(frame, id, body)).StatusCode);
        }

        // Without a version there is nothing to open, no player has anything yet, and only a test names one.
        Assert.Equal(HttpStatusCode.NotFound, (await LaunchedWork.AskAsync(editor, id, new { test = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync($"/api/works/{id}")).StatusCode);
        await TeamPeople.AssertProblemAsync(await LaunchedWork.AskAsync(editor, id, new { release }),
            HttpStatusCode.BadRequest, "invalid-request");
        Assert.False(await db.WorkPlays.AnyAsync());
    }

    [PostgresFact]
    public async Task An_API_key_starts_nothing()
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var workspace = hosts.Publisher();
        var id = await hosts.SeedAsync(db, workspace, Files, Says);
        var key = await TestKeys.MakeAsync(hosts.People.As("publisher"), workspace);
        await using var host = new AyrportApiFactory(hosts.Settings(hosts.People.ConnectionString)) { Accounts = hosts.Accounts };
        using var script = host.ClientFor(key);
        foreach (var body in new object[] { new { }, new { preview = "five" }, new { test = true } })
            Assert.Contains((await LaunchedWork.AskAsync(script, id, body)).StatusCode,
                new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden });
        Assert.False(await db.WorkLaunches.AnyAsync());
    }
}
