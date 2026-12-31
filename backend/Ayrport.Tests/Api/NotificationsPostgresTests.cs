using System.Net;
using System.Net.Http.Json;
using Ayrport.Application.Activity;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Application.Sharing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

/// <summary>What a person hears about: who, in which words, and until when it is new or unread.</summary>
public sealed class NotificationsPostgresTests
{
    [PostgresFact]
    public async Task Editors_hear_of_comments_and_authors_of_replies()
    {
        await using var people = await TeamPeople.CreateAsync();
        var workspace = people.Accounts.Team("works", "owner", ("member", WorkspaceRole.Member), ("viewer", WorkspaceRole.Viewer));
        people.Accounts.Publish(workspace);
        using var owner = people.As("owner");
        using var member = people.As("member");
        using var viewer = people.As("viewer");
        using var player = people.As("player");
        await using var db = people.Db();
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Space Race");
        var (writer, maker) = ("@" + people.Accounts.Handle("player"), "@" + people.Accounts.Handle("owner"));

        var comment = await CommentAsync(player, work, "The jump is late");
        var spoiler = await CommentAsync(player, work, "The moon explodes", spoiler: true);
        var reply = await CommentAsync(owner, work, "Fixed in the next build", comment);

        // The owner's own reply isn't news to the owner, but it is to the other editor and to the player.
        Assert.Equal([spoiler, comment], (await ListAsync(owner)).Select(n => n.Id));
        Assert.Equal([reply, spoiler, comment], (await ListAsync(member)).Select(n => n.Id));
        Assert.Empty(await ListAsync(viewer));
        var first = (await ListAsync(owner))[1];
        Assert.Equal(("comment", $"{writer} commented on Space Race", writer, "The jump is late"), (first.Kind, first.Text, first.By, first.Quote));
        Assert.Equal(("works", $"/artifacts/{work}#comments"), (first.Place, first.Url));
        Assert.Null((await ListAsync(owner))[0].Quote);
        var answer = Assert.Single(await ListAsync(player));
        Assert.Equal(("reply", $"{maker} replied to your comment on Space Race", maker), (answer.Kind, answer.Text, answer.By));

        // A reply to an editor's comment is one entry, as a reply.
        var back = await CommentAsync(player, work, "Thanks!", reply);
        Assert.Equal([("reply", back), ("comment", spoiler), ("comment", comment)], (await ListAsync(owner)).Select(n => (n.Kind, n.Id)));
        Assert.Equal([back], (await ListAsync(owner, "?kind=reply")).Select(n => n.Id));

        // What is withdrawn, hidden or on a title that nobody can open any more is gone.
        (await player.DeleteAsync($"/api/works/{work}/comments/{back}")).EnsureSuccessStatusCode();
        await people.Host("owner").Services.DecideAsync("comment", spoiler, hidden: true);
        Assert.Equal([comment], (await ListAsync(owner)).Select(n => n.Id));
        await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(s => s.SetProperty(g => g.Audience, WorkAudience.Private));
        Assert.Empty(await ListAsync(owner));
        Assert.Empty(await ListAsync(player));
    }

    [PostgresFact]
    public async Task People_hear_of_their_uploads_and_of_what_a_moderator_hid()
    {
        await using var people = await TeamPeople.CreateAsync();
        var workspace = people.Accounts.Team("works", "owner", ("member", WorkspaceRole.Member));
        people.Accounts.Publish(workspace);
        using var owner = people.As("owner");
        using var member = people.As("member");
        using var player = people.As("player");
        await using var db = people.Db();
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Space Race");
        var now = DateTimeOffset.UtcNow;
        var ready = Upload(work, workspace, "owner", now.AddMinutes(-3), null);
        var refused = Upload(work, workspace, "owner", now.AddMinutes(-2), PackageRejections.PrivateFile);
        var unread = Upload(null, workspace, "owner", now.AddMinutes(-1), PackageRejections.Damaged);
        db.WorkUploads.AddRange(ready, refused, unread, Upload(work, workspace, "owner", null, null));
        await db.SaveChangesAsync();

        var uploads = await ListAsync(owner);
        Assert.Equal([unread.Id, refused.Id, ready.Id], uploads.Select(n => n.Id));
        // A file that never became a title has none to name.
        Assert.Equal(("The file that you uploaded can't be used", "/w/works", PackageRejections.Explain(PackageRejections.Damaged)),
            (uploads[0].Text, uploads[0].Url, uploads[0].Quote));
        Assert.Equal(("The new version of Space Race can't be used", PackageRejections.Explain(PackageRejections.PrivateFile)),
            (uploads[1].Text, uploads[1].Quote));
        Assert.Equal(("The new version of Space Race is ready", $"/w/works/works/{work}"), (uploads[2].Text, uploads[2].Url));
        Assert.Empty(await ListAsync(member));

        var comment = await CommentAsync(player, work, "Rude words");
        var decide = people.Host("owner").Services;
        await decide.DecideAsync("comment", comment, hidden: true);
        var hidden = Assert.Single(await ListAsync(player));
        Assert.Equal(("comment-hidden", "A moderator hid your comment on Space Race", "Rude words"), (hidden.Kind, hidden.Text, hidden.Quote));

        await decide.DecideAsync("title", work, hidden: true);
        var held = Assert.Single(await ListAsync(member));
        Assert.Equal(("title-hidden", "A moderator hid Space Race", $"/w/works/works/{work}"), (held.Kind, held.Text, held.Url));
        await decide.DecideAsync("title", work, hidden: false);
        Assert.Empty(await ListAsync(member));
    }

    [PostgresFact]
    public async Task An_entry_is_new_until_the_page_opens_and_unread_until_it_is_opened()
    {
        await using var people = await TeamPeople.CreateAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        using var owner = people.As("owner");
        await using var db = people.Db();
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
        var start = DateTimeOffset.UtcNow.AddHours(-1);
        var builds = Enumerable.Range(0, 35).Select(i => Upload(work, workspace, "owner", start.AddSeconds(i / 2), null)).ToList();
        db.WorkUploads.AddRange(builds);
        await db.SaveChangesAsync();

        Assert.Equal(35, await CountAsync(owner));
        var page = await PageAsync(owner, "");
        var rest = await PageAsync(owner, $"?cursor={page.NextCursor}");
        Assert.Equal((30, 5, null), (page.Items.Count, rest.Items.Count, rest.NextCursor));
        Assert.Equal(35, page.Items.Concat(rest.Items).Select(n => n.Id).Distinct().Count());

        await PostAsync(owner, "seen", null);
        Assert.Equal(0, await CountAsync(owner));
        Assert.All((await PageAsync(owner, "")).Items, n => Assert.Null(n.ReadAt));

        var opened = page.Items[0].Id;
        await PostAsync(owner, "read", new { ids = new[] { opened, Guid.NewGuid() } });
        Assert.NotNull((await PageAsync(owner, "")).Items[0].ReadAt);
        Assert.DoesNotContain((await PageAsync(owner, "?unread=true")).Items, n => n.Id == opened);
        Assert.Equal(opened, (await db.NotificationReads.AsNoTracking().SingleAsync()).ItemId);

        await PostAsync(owner, "read", new { });
        Assert.Empty((await PageAsync(owner, "?unread=true")).Items);
        Assert.All((await PageAsync(owner, "")).Items, n => Assert.NotNull(n.ReadAt));
        Assert.False(await db.NotificationReads.AnyAsync());

        // A title that is hidden a second time is news again.
        var decide = people.Host("owner").Services;
        await decide.DecideAsync("title", work, hidden: true);
        await PostAsync(owner, "read", new { ids = new[] { work } });
        Assert.Equal(0, await CountAsync(owner));
        await decide.DecideAsync("title", work, hidden: false);
        await decide.DecideAsync("title", work, hidden: true);
        Assert.Equal(1, await CountAsync(owner));
    }

    [PostgresFact]
    public async Task Emails_are_about_what_somebody_did_and_go_to_whom_it_concerns_now()
    {
        await using var people = await TeamPeople.CreateAsync();
        var workspace = people.Accounts.Team("works", "owner", ("member", WorkspaceRole.Member),
            ("viewer", WorkspaceRole.Viewer), ("leaver", WorkspaceRole.Member), ("absent", WorkspaceRole.Member));
        people.Accounts.Publish(workspace);
        using var owner = people.As("owner");
        using var member = people.As("member");
        using var player = people.As("player");
        using var viewer = people.As("viewer");
        using var leaver = people.As("leaver");
        await using var db = people.Db();
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Space Race");
        // The app asks for the count on every page, and so learns whose titles these are. "absent" never opened it.
        foreach (var person in new[] { owner, member, viewer, leaver, player }) await CountAsync(person);
        var start = DateTimeOffset.UtcNow;

        var question = await CommentAsync(player, work, "How do I jump?");
        var answer = await CommentAsync(owner, work, "Press space", question);
        db.WorkUploads.Add(Upload(work, workspace, "owner", DateTimeOffset.UtcNow, PackageRejections.PrivateFile));
        await db.SaveChangesAsync();
        people.Accounts.Leave(workspace, "leaver");
        var end = DateTimeOffset.UtcNow;

        await using var scope = people.Host("owner").Services.CreateAsyncScope();
        var unseen = ActivatorUtilities.CreateInstance<UnseenNotifications>(scope.ServiceProvider);
        async Task<string[]> PeopleAsync() =>
            [.. (await unseen.PeopleAsync(start, end, default)).Select(p => p.Sub).Order(StringComparer.Ordinal)];
        async Task<Guid[]> ReadAsync(string sub) => [.. (await unseen.ReadAsync(sub, start, end, default)).Select(n => n.Id)];

        // Who left the Team is asked about and hears nothing. A Viewer and the refused upload aren't worth an email.
        Assert.Equal(["leaver", "member", "owner", "player"], await PeopleAsync());
        Assert.Equal([question], await ReadAsync("owner"));
        Assert.Equal([answer, question], await ReadAsync("member"));
        Assert.Equal([answer], await ReadAsync("player"));
        Assert.Empty(await ReadAsync("leaver"));
        Assert.Empty(await unseen.PeopleAsync(end, end.AddDays(1), default));
        Assert.Empty(await unseen.ReadAsync("member", end, end.AddDays(1), default));

        // What was read isn't sent, and the next email starts where the last one ended.
        await PostAsync(owner, "read", new { ids = new[] { question } });
        await PostAsync(member, "read", new { });
        await PostAsync(player, "seen", null);
        await unseen.SetMailedAsync("player", end, default);
        Assert.Equal(["leaver", "player"], await PeopleAsync());
        var reader = (await unseen.PeopleAsync(start, end, default)).Single(p => p.Sub == "player");
        Assert.True(reader.SeenAt > start && reader.LatestAt > start);
        Assert.Equal(end, reader.MailedAt!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Empty(await ReadAsync("owner"));

        // Someone who asks for a new invitation is waiting for an answer.
        var invitation = Guid.NewGuid();
        db.WorkShareInvitations.Add(new()
        {
            Id = invitation, WorkId = work, Email = "guest@example.com", Status = InvitationStatus.Pending,
            TokenHash = new string('b', 64), InvitedBySubject = "owner", CreatedAt = start.AddDays(-9),
            ExpiresAt = start.AddDays(-2), AskedAt = start.AddTicks(10)
        });
        await db.SaveChangesAsync();
        Assert.Equal(["leaver", "owner", "player"], await PeopleAsync());
        Assert.Equal([invitation], await ReadAsync("owner"));
    }

    [PostgresFact]
    public async Task Refuses_visitors_and_values_the_list_never_gave_out()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var guest = people.Anonymous();
        using var person = people.As("person");
        foreach (var path in new[] { "", "/count" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/notifications" + path)).StatusCode);
        foreach (var query in new[] { "?cursor=nonsense", "?kind=likes" })
            Assert.Equal(HttpStatusCode.BadRequest, (await person.GetAsync("/api/notifications" + query)).StatusCode);
        var many = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await person.PostAsJsonAsync("/api/notifications/read", new { ids = many })).StatusCode);
    }

    private static WorkUploadRecord Upload(Guid? work, string workspace, string by, DateTimeOffset? finished, string? error) => new()
    {
        Id = Guid.NewGuid(), WorkId = work, WorkspaceId = workspace, CreatedBySubject = by, ErrorCode = error,
        Status = finished is null ? WorkUploadStatus.Processing : error is null ? WorkUploadStatus.Ready : WorkUploadStatus.Failed,
        ArchiveSha256 = new string('a', 64), ArchivePath = "upload.ayr", CreatedAt = DateTimeOffset.UtcNow, FinishedAt = finished
    };

    private static async Task<Guid> CommentAsync(HttpClient client, Guid work, string text, Guid? replyTo = null, bool spoiler = false)
    {
        using var response = await client.PostAsJsonAsync($"/api/works/{work}/comments",
            new { text, replyToId = replyTo, spoiler, clientRequestId = Guid.NewGuid() });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Comment>())!.Id;
    }

    private sealed record Comment(Guid Id);

    private sealed record Count(int count);

    private static async Task<IReadOnlyList<NotificationView>> ListAsync(HttpClient client, string query = "") =>
        (await PageAsync(client, query)).Items;

    private static async Task<ListPage<NotificationView>> PageAsync(HttpClient client, string query) =>
        (await client.GetFromJsonAsync<ListPage<NotificationView>>("/api/notifications" + query))!;

    private static async Task<int> CountAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<Count>("/api/notifications/count"))!.count;

    private static async Task PostAsync(HttpClient client, string action, object? body) =>
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/notifications/" + action, body)).StatusCode);
}
