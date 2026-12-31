using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Common;
using Ayrport.Application.Media;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime.Keys;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using static Ayrport.Tests.Media.GameMediaApi;

namespace Ayrport.Tests.Media;

/// <summary>Game media through the real API on PostgreSQL: upload, processing, serving and cleanup.</summary>
public sealed class GameMediaPostgresTests
{
    private static async Task<HttpClient> WithKey(GameMediaApi api, AyrportApiFactory server,
        string subject, params string[] scopes)
    {
        using var issued = await api.SendAsync(HttpMethod.Post, "/api/workspaces/media/api-keys",
            subject, JsonContent.Create(new NewApiKey("Media import", scopes, null)));
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        return server.ClientFor((await issued.Content.ReadFromJsonAsync<MadeApiKey>())!);
    }

    [PostgresFact]
    public async Task Media_keys_can_import_and_verify_draft_art_in_their_own_workspace()
    {
        await using var api = await StartAsync();
        await using var server = api.KeyServer();
        using var reader = await WithKey(api, server, Owner, AgentScopes.Read);
        using var editor = await WithKey(api, server, Owner, AgentScopes.Read, AgentScopes.Write);
        using var viewer = await WithKey(api, server, Viewer, AgentScopes.Read);
        var id = await api.CreateGameAsync(GameAudience.Private, published: false);
        var path = api.StudioBase(id);
        var still = TestImages.Webp(640, 360);
        await AssertProblemAsync(await editor.GetAsync($"/api/workspaces/other/games/{id}/media"),
            HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await viewer.GetAsync(path), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await reader.PostAsync(path, Form(still, "illustration", "Field")),
            HttpStatusCode.Forbidden, "insufficient-scope");
        await AssertProblemAsync(await editor.PostAsync(path, Form(still, "logo", "Mark", "No captions")),
            HttpStatusCode.BadRequest, "invalid-request");

        var first = await api.ReadyImageAsync(id);
        using var upload = await editor.PostAsync(path, Form(still, "illustration", "Mountain pass"));
        Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
        var pending = (await upload.Content.ReadFromJsonAsync<StudioMediaView>(Json))!;
        Assert.Equal(GameMediaStatus.Pending, pending.Status);
        Assert.Equal(1, await api.ProcessAllAsync());
        var item = $"{path}/{pending.Id}";
        var ready = (await reader.GetFromJsonAsync<StudioMediaView>(item, Json))!;
        Assert.Equal(GameMediaStatus.Ready, ready.Status);
        var thumb = ready.Image!.Renditions["thumb"].Url;
        using var head = await reader.SendAsync(new HttpRequestMessage(HttpMethod.Head, thumb));
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        using var bytes = await reader.GetAsync(thumb);
        AssertPrivate(bytes);
        Assert.Equal("image/webp", bytes.Content.Headers.ContentType!.MediaType);
        Assert.Equal(bytes.Content.Headers.ContentLength, head.Content.Headers.ContentLength);

        var edit = new { altText = "Evening at the pass", caption = "Route 1" };
        var order = new { mediaIds = new[] { pending.Id, first } };
        await AssertProblemAsync(await reader.PatchAsJsonAsync(item, edit), HttpStatusCode.Forbidden, "insufficient-scope");
        await AssertProblemAsync(await reader.PutAsJsonAsync($"{path}/order", order), HttpStatusCode.Forbidden, "insufficient-scope");
        Assert.Equal(HttpStatusCode.OK, (await editor.PatchAsJsonAsync(item, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await editor.PutAsJsonAsync($"{path}/order", order)).StatusCode);
        var gallery = (await reader.GetFromJsonAsync<StudioMediaListView>(path, Json))!.Items;
        Assert.Equal(order.mediaIds, gallery.Select(media => media.Id));
        Assert.Equal(edit.altText, gallery[0].AltText);
        await AssertProblemAsync(await reader.DeleteAsync(item), HttpStatusCode.Forbidden, "insufficient-scope");
        Assert.Equal(HttpStatusCode.NoContent, (await editor.DeleteAsync(item)).StatusCode);
        Assert.Equal([first], (await reader.GetFromJsonAsync<StudioMediaListView>(path, Json))!.Items.Select(media => media.Id));
    }

    [PostgresFact]
    public async Task Published_art_requires_write_and_publish()
    {
        await using var api = await StartAsync();
        await using var server = api.KeyServer();
        using var editor = await WithKey(api, server, Owner, AgentScopes.Read, AgentScopes.Write);
        using var publisher = await WithKey(api, server, Owner, AgentScopes.Read, AgentScopes.Write, AgentScopes.Publish);
        var id = await api.CreateGameAsync(GameAudience.Public, published: true);
        var path = api.StudioBase(id);
        var first = await api.ReadyImageAsync(id);
        var item = $"{path}/{first}";
        var logo = TestImages.Webp(256, 256);
        var edit = new { altText = "New title screen" };
        var order = new { mediaIds = new[] { first } };
        await AssertProblemAsync(await editor.PostAsync(path, Form(logo, "logo", "Icon")),
            HttpStatusCode.Forbidden, "insufficient-scope");
        await AssertProblemAsync(await editor.PatchAsJsonAsync(item, edit),
            HttpStatusCode.Forbidden, "insufficient-scope");
        await AssertProblemAsync(await editor.PutAsJsonAsync($"{path}/order", order),
            HttpStatusCode.Forbidden, "insufficient-scope");
        Assert.Equal(HttpStatusCode.OK, (await publisher.PatchAsJsonAsync(item, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await publisher.PutAsJsonAsync($"{path}/order", order)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await publisher.PostAsync(path, Form(logo, "logo", "Icon"))).StatusCode);
        Assert.Equal(1, await api.ProcessAllAsync());
        await AssertProblemAsync(await editor.DeleteAsync(item), HttpStatusCode.Forbidden, "insufficient-scope");
        Assert.Equal(HttpStatusCode.NoContent, (await publisher.DeleteAsync(item)).StatusCode);
    }

    [PostgresFact]
    public async Task An_upload_is_pending_until_processed_then_served_as_webp_to_the_studio()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Private, published: false);

        using var upload = await api.UploadAsync(gameId, TestImages.Jpeg(1600, 900), "screenshot",
            "  A starship over a moon  ", " Lift off ");
        Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
        var pending = (await upload.Content.ReadFromJsonAsync<StudioMediaView>(Json))!;
        Assert.Equal((GameMediaStatus.Pending, "screenshot", "A starship over a moon", "Lift off", (MediaImageView?)null),
            (pending.Status, pending.Kind, pending.AltText, pending.Caption, pending.Image));
        Assert.Equal($"{api.StudioBase(gameId)}/{pending.Id}", upload.Headers.Location!.OriginalString);
        Assert.True(File.Exists(Path.Combine(api.Root, "media-sources", pending.Id.ToString("N"))));
        Assert.Equal(1, (await api.GameAsync(gameId)).MetadataRevision);

        Assert.Equal(1, await api.ProcessAllAsync());

        using var item = await api.GetAsync($"{api.StudioBase(gameId)}/{pending.Id}", Owner);
        var ready = (await item.Content.ReadFromJsonAsync<StudioMediaView>(Json))!;
        Assert.Equal(GameMediaStatus.Ready, ready.Status);
        Assert.False(ready.Image!.Public);
        Assert.Equal(["full", "preview", "thumb"], ready.Image.Renditions.Keys);
        Assert.Equal((1600, 900), (ready.Image.Renditions["full"].Width, ready.Image.Renditions["full"].Height));
        Assert.Equal((480, 270), (ready.Image.Renditions["thumb"].Width, ready.Image.Renditions["thumb"].Height));
        Assert.False(File.Exists(Path.Combine(api.Root, "media-sources", pending.Id.ToString("N"))));
        // Becoming visible is a metadata change.
        Assert.Equal(2, (await api.GameAsync(gameId)).MetadataRevision);

        using var bytes = await api.GetAsync(ready.Image.Renditions["thumb"].Url, Owner);
        Assert.Equal(HttpStatusCode.OK, bytes.StatusCode);
        Assert.Equal("image/webp", bytes.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", bytes.Headers.GetValues("X-Content-Type-Options").Single());
        AssertPrivate(bytes);
        Assert.Equal("same-origin", bytes.Headers.GetValues("Cross-Origin-Resource-Policy").Single());
        using var decoded = SKBitmap.Decode(await bytes.Content.ReadAsByteArrayAsync());
        Assert.Equal((480, 270), (decoded.Width, decoded.Height));
        var etag = bytes.Headers.ETag!.Tag;
        using var again = await api.SendAsync(HttpMethod.Get, ready.Image.Renditions["thumb"].Url, Owner,
            configure: request => request.Headers.TryAddWithoutValidation("If-None-Match", etag));
        Assert.Equal(HttpStatusCode.NotModified, again.StatusCode);
    }

    [PostgresFact]
    public async Task A_new_logo_replaces_the_old_one_when_it_is_ready()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Private, published: false);
        var first = await api.ReadyImageAsync(gameId, "logo", TestImages.Png(600, 400));

        using var second = await api.UploadAsync(gameId, TestImages.Png(300, 300), "logo", "The new logo");
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        // One logo upload at a time.
        using var third = await api.UploadAsync(gameId, TestImages.Png(300, 300), "logo", "Another logo");
        await AssertProblemAsync(third, HttpStatusCode.Conflict, "media-upload-pending");
        var listBefore = await ListAsync(api, gameId);
        Assert.Equal([GameMediaStatus.Ready, GameMediaStatus.Pending], listBefore.Items.Select(i => i.Status));

        await api.ProcessAllAsync();

        var list = await ListAsync(api, gameId);
        var logo = Assert.Single(list.Items);
        Assert.NotEqual(first, logo.Id);
        Assert.Equal(("logo", "The new logo", null), (logo.Kind, logo.AltText, logo.Caption));
        Assert.Equal(["full"], logo.Image!.Renditions.Keys);
        Assert.Equal((300, 300), (logo.Image.Renditions["full"].Width, logo.Image.Renditions["full"].Height));
        using var old = await api.GetAsync($"{api.StudioBase(gameId)}/{first}/full", Owner);
        Assert.Equal(HttpStatusCode.NotFound, old.StatusCode);
        Assert.Equal(1, await api.SweepAsync());
        Assert.False(Directory.Exists(Path.Combine(api.Root, "media", first.ToString("N"))));
    }

    [PostgresFact]
    public async Task A_known_image_id_outside_the_live_gallery_requires_an_editor_preview_or_Studio()
    {
        await using var api = await StartAsync();
        var game = await api.CreateGameAsync(GameAudience.Public, published: true);
        var cover = await api.ReadyImageAsync(game);
        var staged = await api.ReadyImageAsync(game);
        // A ready rendition can remain in storage without belonging to the current public gallery.
        await api.DbAsync(db => db.GameMedia.Where(m => m.Id == staged)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.IsLive, false)));
        Assert.Equal(cover, Assert.Single(await GalleryAsync(api, game)).Id);

        var publicUrl = GameMediaViews.PlayerUrl(game, staged, "thumb", false);
        var previewUrl = GameMediaViews.PlayerUrl(game, staged, "thumb", true);
        using var published = await api.GetAsync(GameMediaViews.PlayerUrl(game, cover, "thumb", false), null);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var denied = await api.SendAsync(method, publicUrl, null);
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            Assert.True(denied.Headers.CacheControl!.NoStore);
            Assert.Null(denied.Headers.ETag);
        }
        using var stranger = await api.GetAsync(previewUrl, Stranger);
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        foreach (var path in new[] { previewUrl, $"{api.StudioBase(game)}/{staged}/thumb" })
        {
            using var editor = await api.GetAsync(path, Owner);
            Assert.Equal(HttpStatusCode.OK, editor.StatusCode);
            Assert.True(editor.Headers.CacheControl!.NoStore);
        }
    }

    [PostgresFact]
    public async Task Player_bytes_follow_the_audience_publication_hiding_and_paid_through_rules()
    {
        await using var api = await StartAsync();
        var listed = await api.CreateGameAsync(GameAudience.Public, published: true);
        var unpublished = await api.CreateGameAsync(GameAudience.Public, published: false);
        var draft = await api.CreateGameAsync(GameAudience.Private, published: false);
        var team = await api.CreateGameAsync(GameAudience.Team, published: true);
        var people = await api.CreateGameAsync(GameAudience.People, published: true);
        var hidden = await api.CreateGameAsync(GameAudience.Public, published: true);
        var images = new Dictionary<Guid, Guid>();
        foreach (var game in new[] { listed, unpublished, draft, team, people, hidden })
            images[game] = await api.ReadyImageAsync(game);
        await api.Services.DecideAsync("title", hidden, hidden: true);
        await api.DbAsync(async db =>
        {
            db.GamePlayGrants.Add(new() { GameId = people, Subject = Guest, Email = "guest@example.com" });
            await db.SaveChangesAsync();
        });

        string Player(Guid game, bool preview = false) =>
            GameMediaViews.PlayerUrl(game, images[game], "thumb", preview);
        string StudioUrl(Guid game) => $"{api.StudioBase(game)}/{images[game]}/thumb";

        var expectations = new (string Path, string? Subject, HttpStatusCode Status, string? Cache)[]
        {
            // A listed game: anyone, cached publicly.
            (Player(listed), null, HttpStatusCode.OK, "public"),
            (Player(listed), Stranger, HttpStatusCode.OK, "public"),
            // A public draft can be previewed by its publisher.
            (Player(unpublished), null, HttpStatusCode.NotFound, null),
            (Player(unpublished), Stranger, HttpStatusCode.NotFound, null),
            (Player(unpublished, preview: true), Owner, HttpStatusCode.OK, "private"),
            (Player(unpublished, preview: true), Viewer, HttpStatusCode.NotFound, null),
            // A private draft: never anonymous, never to a stranger; the studio and its preview see it.
            (Player(draft), null, HttpStatusCode.NotFound, null),
            (Player(draft), Stranger, HttpStatusCode.NotFound, null),
            (Player(draft), Owner, HttpStatusCode.NotFound, null),
            (Player(draft, preview: true), Owner, HttpStatusCode.OK, "private"),
            (Player(draft, preview: true), Stranger, HttpStatusCode.NotFound, null),
            (StudioUrl(draft), Owner, HttpStatusCode.OK, "private"),
            (StudioUrl(draft), Viewer, HttpStatusCode.NotFound, null),
            (StudioUrl(draft), Stranger, HttpStatusCode.NotFound, null),
            (StudioUrl(draft), null, HttpStatusCode.Unauthorized, null),
            // Team: every member, Viewers included, and no one else.
            (Player(team), Viewer, HttpStatusCode.OK, "private"),
            (Player(team), Owner, HttpStatusCode.OK, "private"),
            (Player(team), Stranger, HttpStatusCode.NotFound, null),
            (Player(team), null, HttpStatusCode.NotFound, null),
            // People: the person granted play, not others.
            (Player(people), Guest, HttpStatusCode.OK, "private"),
            (Player(people), Stranger, HttpStatusCode.NotFound, null),
            (Player(people), null, HttpStatusCode.NotFound, null),
            // Hiding blocks player and studio media.
            (Player(hidden), null, HttpStatusCode.NotFound, null),
            (Player(hidden, preview: true), Owner, HttpStatusCode.NotFound, null),
            (StudioUrl(hidden), Owner, HttpStatusCode.NotFound, null),
            // Unknown renditions and a gallery image's id under another game.
            (GameMediaViews.PlayerUrl(listed, images[listed], "original", false), null, HttpStatusCode.NotFound, null),
            (GameMediaViews.PlayerUrl(listed, images[team], "thumb", false), null, HttpStatusCode.NotFound, null)
        };
        foreach (var (path, subject, status, cache) in expectations)
        {
            using var response = await api.GetAsync(path, subject);
            Assert.True(status == response.StatusCode, $"{path} as {subject ?? "anonymous"}: {response.StatusCode}");
            if (cache == "public")
                AssertPublic(response);
            else if (cache == "private")
                AssertPrivate(response);
            if (status == HttpStatusCode.OK)
                Assert.Equal("image/webp", response.Content.Headers.ContentType!.MediaType);

            // HEAD answers exactly as GET after the same access check: status, caching, type, length, no bytes.
            using var head = await api.SendAsync(HttpMethod.Head, path, subject);
            Assert.True(status == head.StatusCode, $"HEAD {path} as {subject ?? "anonymous"}: {head.StatusCode}");
            Assert.Equal(response.Headers.CacheControl?.ToString(), head.Headers.CacheControl?.ToString());
            Assert.Equal(response.Headers.ETag, head.Headers.ETag);
            if (status == HttpStatusCode.OK)
            {
                // (A denial's problem body is dropped by Kestrel on HEAD; the in-memory test server keeps it.)
                Assert.Empty(await head.Content.ReadAsByteArrayAsync());
                Assert.Equal("image/webp", head.Content.Headers.ContentType!.MediaType);
                Assert.Equal((await response.Content.ReadAsByteArrayAsync()).Length,
                    head.Content.Headers.ContentLength);
                Assert.Equal(["nosniff"], head.Headers.GetValues("X-Content-Type-Options"));
                Assert.Equal(response.Headers.Contains("Cross-Origin-Resource-Policy"),
                    head.Headers.Contains("Cross-Origin-Resource-Policy"));
            }
        }
        using (var cached = await api.SendAsync(HttpMethod.Head, Player(listed), null, configure: request =>
                   request.Headers.TryAddWithoutValidation("If-None-Match", "*")))
            Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
        using (var absent = await api.SendAsync(HttpMethod.Head, Player(draft), null, configure: request =>
                   request.Headers.TryAddWithoutValidation("If-None-Match", "*")))
            Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);

        // Public caching never runs past the paid-through boundary...
        api.Accounts.Publish(api.WorkspaceId, DateTimeOffset.UtcNow.AddSeconds(90));
        using (var soon = await api.GetAsync(Player(listed), null))
            Assert.InRange(soon.Headers.CacheControl!.MaxAge!.Value.TotalSeconds, 80, 90);
        // ...and once it has passed, players get nothing while the studio keeps its media.
        api.Accounts.Publish(api.WorkspaceId, DateTimeOffset.UtcNow.AddSeconds(-1));
        foreach (var (path, subject) in new[] { (Player(listed), (string?)null), (Player(team), Viewer),
                     (Player(people), Guest), (Player(draft, preview: true), Owner) })
        {
            using var expired = await api.GetAsync(path, subject);
            Assert.True(HttpStatusCode.NotFound == expired.StatusCode, $"{path} as {subject} after expiry");
        }
        using var studio = await api.GetAsync(StudioUrl(draft), Owner);
        Assert.Equal(HttpStatusCode.OK, studio.StatusCode);
    }

    [PostgresFact]
    public async Task Processed_media_and_edits_are_visible_immediately_on_a_published_game()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Public, published: true);
        var game = await api.GameAsync(gameId);
        Assert.Contains(await CatalogAsync(api), card => card.Id == gameId);

        // A pending upload changes nothing a player sees.
        using (var upload = await api.UploadAsync(gameId, TestImages.Png(1280, 720)))
            Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
        Assert.True((await api.GameAsync(gameId)).IsPublished);
        Assert.Empty(await GalleryAsync(api, gameId));

        // The processor commits the ready image and the listing revision together.
        await api.ProcessAllAsync();
        var after = await api.GameAsync(gameId);
        Assert.Equal((game.MetadataRevision + 1, true, game.MetadataRevision + 1),
            (after.MetadataRevision, after.IsPublished, after.LiveMetadataRevision));
        var image = (await ListAsync(api, gameId)).Items.Single().Id;
        Assert.Equal(image, Assert.Single(await GalleryAsync(api, gameId)).Id);
        using (var preview = await api.GetAsync(GameMediaViews.PlayerUrl(gameId, image, "thumb", true), Owner))
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);

        var card = (await CatalogAsync(api)).Single(c => c.Id == gameId);
        var cover = Assert.Single(card.Media.Gallery);
        Assert.True(cover.Public);
        using (var bytes = await api.GetAsync(cover.Renditions["thumb"].Url, null))
        {
            Assert.Equal(HttpStatusCode.OK, bytes.StatusCode);
            AssertPublic(bytes);
        }

        // Text, order and deletion each update the visible gallery and advance the revision.
        var second = await api.ReadyImageAsync(gameId);
        var revision = (await api.GameAsync(gameId)).MetadataRevision;
        using (var edit = await api.SendAsync(HttpMethod.Patch, $"{api.StudioBase(gameId)}/{cover.Id}", Owner,
                   JsonContent.Create(new { altText = "A new description", caption = "New caption" })))
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.Equal((revision + 1, true), await RevisionAsync(api, gameId));
        Assert.Equal("A new description", (await GalleryAsync(api, gameId))[0].AltText);
        using (var reorder = await api.SendAsync(HttpMethod.Put, $"{api.StudioBase(gameId)}/order", Owner,
                   JsonContent.Create(new { mediaIds = new[] { second, cover.Id } })))
            Assert.Equal(HttpStatusCode.OK, reorder.StatusCode);
        Assert.Equal((revision + 2, true), await RevisionAsync(api, gameId));
        Assert.Equal([second, cover.Id], (await GalleryAsync(api, gameId)).Select(m => m.Id));
        using (var delete = await api.SendAsync(HttpMethod.Delete, $"{api.StudioBase(gameId)}/{second}", Owner))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal((revision + 3, true), await RevisionAsync(api, gameId));
        var live = await GalleryAsync(api, gameId);
        Assert.Equal([(cover.Id, "A new description")], live.Select(i => (i.Id, i.AltText)));
        using (var gone = await api.GetAsync(GameMediaViews.PlayerUrl(gameId, second, "thumb", false), null))
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal(1, await api.SweepAsync());

        // Unchanged text and a pending item's text don't touch the revision.
        revision = (await api.GameAsync(gameId)).MetadataRevision;
        using (var same = await api.SendAsync(HttpMethod.Patch, $"{api.StudioBase(gameId)}/{cover.Id}", Owner,
                   JsonContent.Create(new { altText = "A new description", caption = "New caption" })))
            Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        using var pendingUpload = await api.UploadAsync(gameId, TestImages.Png(1280, 720));
        var pendingItem = (await pendingUpload.Content.ReadFromJsonAsync<StudioMediaView>(Json))!;
        using (var edit = await api.SendAsync(HttpMethod.Patch, $"{api.StudioBase(gameId)}/{pendingItem.Id}", Owner,
                   JsonContent.Create(new { altText = "Still processing", caption = (string?)null })))
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.Equal((revision, true), await RevisionAsync(api, gameId));
    }

    [PostgresFact]
    public async Task Details_carry_media_whose_urls_have_the_same_access_as_the_read()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Team, published: true);
        var logo = await api.ReadyImageAsync(gameId, "logo", TestImages.Png(256, 256), "The logo");
        var shot = await api.ReadyImageAsync(gameId, "illustration");
        var third = await api.ReadyImageAsync(gameId, "screenshot");

        using var member = await api.GetAsync($"/api/games/{gameId}", Viewer);
        var details = (await member.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("media");
        Assert.Equal(logo, details.GetProperty("logo").GetProperty("id").GetGuid());
        Assert.False(details.GetProperty("logo").GetProperty("public").GetBoolean());
        Assert.Equal([shot, third], details.GetProperty("gallery").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(["illustration", "screenshot"], details.GetProperty("gallery").EnumerateArray()
            .Select(i => i.GetProperty("kind").GetString()));

        using var preview = await api.GetAsync($"/api/games/{gameId}?preview=true", Owner);
        var url = (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("media").GetProperty("logo")
            .GetProperty("renditions").GetProperty("full").GetProperty("url").GetString()!;
        Assert.EndsWith("?preview=true", url);
        using var bytes = await api.GetAsync(url, Owner);
        Assert.Equal(HttpStatusCode.OK, bytes.StatusCode);
        using var stranger = await api.GetAsync(url, Stranger);
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
    }

    [PostgresFact]
    public async Task Uploads_need_publishing_rights_an_active_plan_and_an_unhidden_game()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Private, published: false);
        var image = TestImages.Png(640, 360);

        using (var viewer = await api.UploadAsync(gameId, image, subject: Viewer))
            await AssertProblemAsync(viewer, HttpStatusCode.Forbidden, "publisher-role-required");
        using (var stranger = await api.UploadAsync(gameId, image, subject: Stranger))
            await AssertProblemAsync(stranger, HttpStatusCode.NotFound, "not-found");
        using (var wrongWorkspace = await api.SendAsync(HttpMethod.Post,
                   $"/api/workspaces/ws_other/games/{gameId}/media", Owner, Form(image, "screenshot", "Alt")))
            await AssertProblemAsync(wrongWorkspace, HttpStatusCode.NotFound, "not-found");
        using (var crossSite = await api.SendAsync(HttpMethod.Post, api.StudioBase(gameId), Owner,
                   Form(image, "screenshot", "Alt"), r => r.Headers.Add("Sec-Fetch-Site", "cross-site")))
            await AssertProblemAsync(crossSite, HttpStatusCode.Forbidden, "cross-site-request");

        var item = await api.ReadyImageAsync(gameId);
        api.Accounts.Publish(api.WorkspaceId, DateTimeOffset.UtcNow.AddMinutes(-1));
        using (var expired = await api.UploadAsync(gameId, image))
            await AssertProblemAsync(expired, HttpStatusCode.PaymentRequired, "publishing-plan-required");
        using (var edit = await api.SendAsync(HttpMethod.Patch, $"{api.StudioBase(gameId)}/{item}", Owner,
                   JsonContent.Create(new { altText = "Changed" })))
            await AssertProblemAsync(edit, HttpStatusCode.PaymentRequired, "publishing-plan-required");
        // Listing and removing need no plan, as for releases.
        using (var list = await api.GetAsync(api.StudioBase(gameId), Owner))
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using (var viewerDelete = await api.SendAsync(HttpMethod.Delete, $"{api.StudioBase(gameId)}/{item}", Viewer))
            await AssertProblemAsync(viewerDelete, HttpStatusCode.NotFound, "not-found");
        using (var delete = await api.SendAsync(HttpMethod.Delete, $"{api.StudioBase(gameId)}/{item}", Owner))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        api.Accounts.Publish(api.WorkspaceId, DateTimeOffset.UtcNow.AddHours(1));
        await api.DbAsync(db => db.Games.Where(g => g.Id == gameId)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow)));
        using (var hidden = await api.UploadAsync(gameId, image))
            await AssertProblemAsync(hidden, HttpStatusCode.Conflict, "title-hidden");
    }

    public static TheoryData<string, string, string, string?, HttpStatusCode, string> Refusals()
    {
        var png = Convert.ToBase64String(TestImages.Png(640, 360));
        return new()
        {
            { "no alt text", png, "screenshot", null, HttpStatusCode.BadRequest, "invalid-request" },
            { "blank alt text", png, "screenshot", "   ", HttpStatusCode.BadRequest, "invalid-request" },
            { "long alt text", png, "screenshot", new string('a', 251), HttpStatusCode.BadRequest, "invalid-request" },
            { "control character", png, "screenshot", "Line\nbreak", HttpStatusCode.BadRequest, "invalid-request" },
            { "bidi override", png, "screenshot", "gpj.‮exe", HttpStatusCode.BadRequest, "invalid-request" },
            { "unknown kind", png, "banner", "Alt", HttpStatusCode.BadRequest, "invalid-request" },
            { "svg logo", Convert.ToBase64String("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 640 640'/>"u8.ToArray()), "logo",
                "Alt", HttpStatusCode.UnsupportedMediaType, "unsupported-image" },
            { "svg without a size", Convert.ToBase64String("<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray()), "screenshot",
                "Alt", (HttpStatusCode)422, "invalid-image" },
            { "polyglot", Convert.ToBase64String([.. TestImages.Png(640, 360), .. "PK\u0005\u0006"u8.ToArray()]),
                "screenshot", "Alt", (HttpStatusCode)422, "invalid-image" },
            { "animated", Convert.ToBase64String(TestImages.AnimatedWebp(640, 360)), "screenshot", "Alt",
                (HttpStatusCode)422, "invalid-image" },
            { "bomb", Convert.ToBase64String(TestImages.PngBomb(20_000, 20_000)), "screenshot", "Alt",
                (HttpStatusCode)422, "image-dimensions" },
            { "small gallery image", Convert.ToBase64String(TestImages.Png(300, 160)), "illustration", "Alt",
                (HttpStatusCode)422, "image-dimensions" },
            { "small logo", Convert.ToBase64String(TestImages.Png(100, 100)), "logo", "Alt",
                (HttpStatusCode)422, "image-dimensions" },
            { "empty file", "", "screenshot", "Alt", HttpStatusCode.BadRequest, "invalid-request" }
        };
    }

    [PostgresTheory]
    [MemberData(nameof(Refusals))]
    public async Task Refuses_every_invalid_upload_with_its_code(string name, string file, string kind,
        string? altText, HttpStatusCode status, string code)
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Private, published: false);

        using var response = await api.UploadAsync(gameId, Convert.FromBase64String(file), kind, altText);

        await AssertProblemAsync(response, status, code, name);
        Assert.Empty((await ListAsync(api, gameId)).Items);
        Assert.False(Directory.Exists(Path.Combine(api.Root, "media-sources")) &&
            Directory.EnumerateFiles(Path.Combine(api.Root, "media-sources")).Any());
    }

    [PostgresFact]
    public async Task Text_limits_hold_at_their_edges_and_a_logo_has_no_caption()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Private, published: false);

        using (var longest = await api.UploadAsync(gameId, TestImages.Png(640, 360), "screenshot",
                   new string('a', 250), new string('c', 200)))
            Assert.Equal(HttpStatusCode.Accepted, longest.StatusCode);
        using (var caption = await api.UploadAsync(gameId, TestImages.Png(640, 360), "screenshot", "Alt",
                   new string('c', 201)))
            await AssertProblemAsync(caption, HttpStatusCode.BadRequest, "invalid-request");
        using (var logo = await api.UploadAsync(gameId, TestImages.Png(300, 300), "logo", "Alt", "A caption"))
            await AssertProblemAsync(logo, HttpStatusCode.BadRequest, "invalid-request");
        var logoId = await api.ReadyImageAsync(gameId, "logo", TestImages.Png(300, 300));
        using (var logoCaption = await api.SendAsync(HttpMethod.Patch, $"{api.StudioBase(gameId)}/{logoId}", Owner,
                   JsonContent.Create(new { altText = "Alt", caption = "No" })))
            await AssertProblemAsync(logoCaption, HttpStatusCode.BadRequest, "invalid-request");
        using (var logoKind = await api.SendAsync(HttpMethod.Patch, $"{api.StudioBase(gameId)}/{logoId}", Owner,
                   JsonContent.Create(new { altText = "Alt", kind = "screenshot" })))
            await AssertProblemAsync(logoKind, HttpStatusCode.BadRequest, "invalid-request");
    }

    [PostgresFact]
    public async Task Refuses_an_upload_over_the_byte_limit()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Private, published: false);

        using var response = await api.UploadAsync(gameId, new byte[GameMediaLimits.MaxBytes + 1]);

        await AssertProblemAsync(response, HttpStatusCode.RequestEntityTooLarge, "image-too-large");
    }

    [PostgresFact]
    public async Task The_gallery_holds_eight_images_and_failed_ones_do_not_count()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Private, published: false);
        for (var i = 0; i < GameMediaLimits.MaxGalleryImages; i++)
            using (var upload = await api.UploadAsync(gameId, TestImages.Png(640, 360)))
                Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);

        using (var ninth = await api.UploadAsync(gameId, TestImages.Png(640, 360)))
            await AssertProblemAsync(ninth, HttpStatusCode.Conflict, "media-limit-reached");
        // A logo is not a gallery image.
        using (var logo = await api.UploadAsync(gameId, TestImages.Png(300, 300), "logo", "The logo"))
            Assert.Equal(HttpStatusCode.Accepted, logo.StatusCode);

        var first = (await ListAsync(api, gameId)).Items.First(i => i.Kind != "logo");
        await api.DbAsync(db => db.GameMedia.Where(m => m.Id == first.Id).ExecuteUpdateAsync(set => set
            .SetProperty(m => m.Status, GameMediaStatus.Failed).SetProperty(m => m.ErrorCode, "invalid-image")));
        using (var replacement = await api.UploadAsync(gameId, TestImages.Png(640, 360)))
            Assert.Equal(HttpStatusCode.Accepted, replacement.StatusCode);
        using (var tenth = await api.UploadAsync(gameId, TestImages.Png(640, 360)))
            await AssertProblemAsync(tenth, HttpStatusCode.Conflict, "media-limit-reached");
    }

    [PostgresFact]
    public async Task Concurrent_uploads_never_overfill_the_gallery()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Private, published: false);

        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ =>
            api.UploadAsync(gameId, TestImages.Png(640, 360))));

        Assert.Equal(GameMediaLimits.MaxGalleryImages, responses.Count(r => r.StatusCode == HttpStatusCode.Accepted));
        Assert.Equal(GameMediaLimits.MaxGalleryImages, (await ListAsync(api, gameId)).Items.Count);
        Assert.Equal(GameMediaLimits.MaxGalleryImages,
            Directory.EnumerateFiles(Path.Combine(api.Root, "media-sources")).Count());
        foreach (var response in responses) response.Dispose();
    }

    [PostgresFact]
    public async Task A_damaged_image_fails_processing_with_its_code_and_leaves_nothing_behind()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Private, published: false);
        var png = TestImages.Png(640, 360);
        var idat = System.Text.Encoding.Latin1.GetString(png).IndexOf("IDAT", StringComparison.Ordinal);
        for (var i = idat + 10; i < idat + 60; i++) png[i] ^= 0x5A;

        using var upload = await api.UploadAsync(gameId, png);
        Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
        await api.ProcessAllAsync();

        var item = Assert.Single((await ListAsync(api, gameId)).Items);
        Assert.Equal((GameMediaStatus.Failed, "invalid-image", (MediaImageView?)null),
            (item.Status, item.ErrorCode, item.Image));
        Assert.Equal(1, (await api.GameAsync(gameId)).MetadataRevision);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(api.Root, "media-sources")));
        Assert.False(Directory.Exists(Path.Combine(api.Root, "media", item.Id.ToString("N"))));
    }

    [PostgresFact]
    public async Task The_gallery_is_reordered_only_by_a_full_permutation()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Private, published: false);
        var logo = await api.ReadyImageAsync(gameId, "logo", TestImages.Png(300, 300));
        var a = await api.ReadyImageAsync(gameId);
        var b = await api.ReadyImageAsync(gameId);
        var c = await api.ReadyImageAsync(gameId);

        using (var reorder = await api.SendAsync(HttpMethod.Put, $"{api.StudioBase(gameId)}/order", Owner,
                   JsonContent.Create(new { mediaIds = new[] { c, a, b } })))
        {
            Assert.Equal(HttpStatusCode.OK, reorder.StatusCode);
            var list = (await reorder.Content.ReadFromJsonAsync<StudioMediaListView>(Json))!;
            Assert.Equal([logo, c, a, b], list.Items.Select(i => i.Id));
        }
        foreach (var ids in new[] { new[] { c, a }, [c, a, b, logo], [c, a, Guid.NewGuid()] })
            using (var invalid = await api.SendAsync(HttpMethod.Put, $"{api.StudioBase(gameId)}/order", Owner,
                       JsonContent.Create(new { mediaIds = ids })))
                await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "invalid-request");
        using (var duplicate = await api.SendAsync(HttpMethod.Put, $"{api.StudioBase(gameId)}/order", Owner,
                   JsonContent.Create(new { mediaIds = new[] { c, c, a } })))
            await AssertProblemAsync(duplicate, HttpStatusCode.BadRequest, "invalid-request");
        using var details = await api.GetAsync($"/api/games/{gameId}?preview=true", Owner);
        Assert.Equal([c, a, b], (await details.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("media")
            .GetProperty("gallery").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
    }

    [PostgresFact]
    public async Task Deleting_hides_at_once_and_the_sweep_removes_files_and_rows()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Private, published: false);
        var ready = await api.ReadyImageAsync(gameId);
        using var pendingUpload = await api.UploadAsync(gameId, TestImages.Png(640, 360));
        var pending = (await pendingUpload.Content.ReadFromJsonAsync<StudioMediaView>(Json))!.Id;
        var readyFiles = Path.Combine(api.Root, "media", ready.ToString("N"));
        var pendingSource = Path.Combine(api.Root, "media-sources", pending.ToString("N"));
        Assert.Equal(3, Directory.EnumerateFiles(readyFiles).Count());

        foreach (var id in new[] { ready, pending })
            using (var delete = await api.SendAsync(HttpMethod.Delete, $"{api.StudioBase(gameId)}/{id}", Owner))
                Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        using (var gone = await api.GetAsync($"{api.StudioBase(gameId)}/{ready}/full", Owner))
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        using (var again = await api.SendAsync(HttpMethod.Delete, $"{api.StudioBase(gameId)}/{ready}", Owner))
            Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Empty((await ListAsync(api, gameId)).Items);
        // The deleted pending upload is never processed.
        Assert.Equal(0, await api.ProcessAllAsync());

        Assert.Equal(2, await api.SweepAsync());
        Assert.False(Directory.Exists(readyFiles));
        Assert.False(File.Exists(pendingSource));
        Assert.Equal(0, await api.DbAsync(db => db.GameMedia.CountAsync(m => m.GameId == gameId)));
        Assert.Equal(0, await api.DbAsync(db => db.GameMediaRenditions.CountAsync(r => r.MediaId == ready)));
    }

    [PostgresFact]
    public async Task A_hidden_game_lists_its_media_without_urls_in_the_studio()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Private, published: false);
        await api.ReadyImageAsync(gameId);
        await api.DbAsync(db => db.Games.Where(g => g.Id == gameId)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow)));

        var item = Assert.Single((await ListAsync(api, gameId)).Items);

        Assert.Equal((GameMediaStatus.Ready, (MediaImageView?)null), (item.Status, item.Image));
    }

    [PostgresTheory]
    [InlineData("story")]
    [InlineData("poem")]
    [InlineData("image")]
    [InlineData("track")]
    public async Task Retired_formats_cannot_show_or_edit_existing_listing_art_or_release_notes(string kind)
    {
        await using var api = await StartAsync();
        var id = await api.CreateGameAsync(GameAudience.Public, published: true);
        var first = await api.ReadyImageAsync(id, altText: "Keep");
        var second = await api.ReadyImageAsync(id);
        var revision = await RevisionAsync(api, id);
        var release = (await api.GameAsync(id)).ActiveReleaseId;
        var releaseUrl = $"/api/workspaces/{api.WorkspaceId}/games/{id}/releases/{release}";
        var path = api.StudioBase(id);
        var item = $"{path}/{first}";
        var thumb = GameMediaViews.PlayerUrl(id, first, "thumb", preview: false);
        using (var before = await api.GetAsync(thumb, null))
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        // Simulate a leftover row with a live gallery, bypassing the normal immutable-kind restriction.
        await api.DbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"Games\" SET \"Kind\" = {kind} WHERE \"Id\" = {id}"));
        await using var server = api.KeyServer();
        using var editor = await WithKey(api, server, Owner, AgentScopes.Read, AgentScopes.Write, AgentScopes.Publish);
        await AssertProblemAsync(await api.GetAsync(thumb, null), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await api.GetAsync($"{thumb}?preview=true", Owner), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await api.GetAsync($"{item}/thumb", Owner), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await editor.GetAsync(path), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await editor.GetAsync(item), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await editor.PostAsync(path, Form(TestImages.Png(640, 360), "screenshot", "New")),
            HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await editor.PatchAsJsonAsync(item, new { altText = "Edited" }),
            HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await editor.PutAsJsonAsync($"{path}/order", new { mediaIds = new[] { second, first } }),
            HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await editor.DeleteAsync(item), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await editor.PatchAsJsonAsync(releaseUrl, new { notes = "Updated" }),
            HttpStatusCode.NotFound, "not-found");
        Assert.Equal(revision, await RevisionAsync(api, id));
        await api.DbAsync(async db =>
        {
            var repository = new GameMediaRepository(db);
            Assert.Empty((await repository.ListLiveAsync([id]))[id]);
            Assert.Empty((await repository.ListReadyAsync([id]))[id]);
            Assert.Equal(MediaChangeOutcome.NotFound, await repository.DeleteAsync(id, first, DateTimeOffset.UtcNow));
            var rows = await db.GameMedia.Where(m => m.GameId == id && m.DeletedAt == null)
                .OrderBy(m => m.Position).ToListAsync();
            Assert.Equal([first, second], rows.Select(m => m.Id));
            Assert.Equal("Keep", rows[0].AltText);
        });

        // The same key can still edit an artifact in the same workspace.
        var game = await api.CreateGameAsync(GameAudience.Private, published: false);
        var image = await api.ReadyImageAsync(game);
        using var changed = await editor.PatchAsJsonAsync($"{api.StudioBase(game)}/{image}", new { altText = "Edited" });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
    }

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_hidden_title_keeps_its_gallery_as_it_was_for_browser_and_key_writes(bool published)
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(published ? GameAudience.Public : GameAudience.Private, published);
        var first = await api.ReadyImageAsync(gameId, altText: "First");
        var second = await api.ReadyImageAsync(gameId, altText: "Second");
        await using var server = api.KeyServer();
        using var editor = await WithKey(api, server, Owner, AgentScopes.Read, AgentScopes.Write, AgentScopes.Publish);
        var path = api.StudioBase(gameId);
        var item = $"{path}/{first}";
        await api.Services.DecideAsync("title", gameId, hidden: true);
        var revision = await RevisionAsync(api, gameId);
        var edit = new { altText = "Changed", kind = "illustration" };
        var order = new { mediaIds = new[] { second, first } };
        await AssertProblemAsync(await editor.PatchAsJsonAsync(item, edit), HttpStatusCode.Conflict, "title-hidden");
        await AssertProblemAsync(await editor.PutAsJsonAsync($"{path}/order", order),
            HttpStatusCode.Conflict, "title-hidden");
        using var delete = await api.SendAsync(HttpMethod.Delete, item, Owner);
        await AssertProblemAsync(delete, HttpStatusCode.Conflict, "title-hidden");
        using var stranger = await api.SendAsync(HttpMethod.Delete, item, Stranger);
        await AssertProblemAsync(stranger, HttpStatusCode.NotFound, "not-found");

        // The decision may also arrive after authorization, before the database write.
        await api.DbAsync(async db =>
        {
            var repository = new GameMediaRepository(db);
            var now = DateTimeOffset.UtcNow;
            var change = await repository.UpdateAsync(gameId, first, GameMediaKind.Screenshot, "Edited", null, now, false);
            Assert.Equal(MediaChangeOutcome.Hidden, change.Outcome);
            Assert.Equal(MediaChangeOutcome.Hidden, await repository.ReorderAsync(gameId, order.mediaIds, now, draftOnly: false));
            Assert.Equal(MediaChangeOutcome.Hidden, await repository.DeleteAsync(gameId, first, now));
        });

        Assert.Equal(0, await api.SweepAsync());
        var images = (await ListAsync(api, gameId)).Items;
        Assert.Equal(new[] { first, second }, images.Select(image => image.Id));
        Assert.Equal("First", images[0].AltText);
        Assert.Equal(revision, await RevisionAsync(api, gameId));
    }

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_logo_pending_when_the_title_is_hidden_cannot_replace_the_original(bool published)
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(published ? GameAudience.Public : GameAudience.Private, published);
        var original = await api.ReadyImageAsync(gameId, "logo", TestImages.Png(256, 256));
        using var upload = await api.UploadAsync(gameId, TestImages.Png(300, 300), "logo");
        Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
        await api.DbAsync(db => db.Games.Where(g => g.Id == gameId)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow)));

        Assert.Equal(1, await api.ProcessAllAsync());
        Assert.Equal(0, await api.SweepAsync());
        var items = (await ListAsync(api, gameId)).Items;
        Assert.Equal(original, Assert.Single(items, image => image.Status == GameMediaStatus.Ready).Id);
        Assert.Equal("title-hidden", Assert.Single(items, image => image.Status == GameMediaStatus.Failed).ErrorCode);
    }

    [PostgresFact]
    public async Task Without_storage_media_is_unavailable_and_manifests_are_empty()
    {
        await using var api = await StartAsync("disabled");
        var gameId = await api.CreateGameAsync(GameAudience.Team, published: true);

        using var upload = await api.UploadAsync(gameId, TestImages.Png(640, 360));
        await AssertProblemAsync(upload, HttpStatusCode.ServiceUnavailable, "media-unavailable");
        var list = await ListAsync(api, gameId);
        Assert.Empty(list.Items);
        Assert.Equal(GameMediaLimits.MaxGalleryImages, list.Limits.MaxGalleryImages);
        using var details = await api.GetAsync($"/api/games/{gameId}", Viewer);
        var media = (await details.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("media");
        Assert.Equal(JsonValueKind.Null, media.GetProperty("logo").ValueKind);
        Assert.Empty(media.GetProperty("gallery").EnumerateArray());
    }

    private static async Task<(int, bool)> RevisionAsync(GameMediaApi api, Guid gameId)
    {
        var game = await api.GameAsync(gameId);
        return (game.MetadataRevision, game.IsPublished);
    }

    private static async Task<StudioMediaListView> ListAsync(GameMediaApi api, Guid gameId)
    {
        using var response = await api.GetAsync(api.StudioBase(gameId), Owner);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StudioMediaListView>(Json))!;
    }

    private static async Task<List<CatalogCard>> CatalogAsync(GameMediaApi api)
    {
        var cards = new List<CatalogCard>();
        string? cursor = null;
        do
        {
            using var response = await api.GetAsync("/api/games" + (cursor is null ? "" : "?cursor=" + cursor), null);
            var page = (await response.Content.ReadFromJsonAsync<ListPage<CatalogCard>>(Json))!;
            cards.AddRange(page.Items);
            cursor = page.NextCursor;
        } while (cursor is not null);
        return cards;
    }

    private sealed record CatalogCard(Guid Id, string Slug, GameMediaView Media);

    /// <summary>The gallery an anonymous player sees on the game's page.</summary>
    private static async Task<IReadOnlyList<MediaImageView>> GalleryAsync(GameMediaApi api, Guid gameId)
    {
        using var response = await api.GetAsync($"/api/games/{gameId}", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CatalogCard>(Json))!.Media.Gallery;
    }

    private static void AssertPublic(HttpResponseMessage response)
    {
        var cache = response.Headers.CacheControl!;
        Assert.True(cache.Public && !cache.Private && !cache.NoStore, cache.ToString());
        Assert.InRange(cache.MaxAge!.Value.TotalSeconds, 1, GameMediaAccess.PublicMaxAgeSeconds);
        Assert.False(response.Headers.Contains("Cross-Origin-Resource-Policy"));
    }

    private static void AssertPrivate(HttpResponseMessage response)
    {
        var cache = response.Headers.CacheControl!;
        Assert.True(cache.Private && cache.NoStore && !cache.Public && cache.MaxAge is null, cache.ToString());
        Assert.Equal("same-origin", response.Headers.GetValues("Cross-Origin-Resource-Policy").Single());
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code,
        string? because = null)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(status == response.StatusCode, $"{because} expected {status}, got {response.StatusCode}: {body}");
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }
}
