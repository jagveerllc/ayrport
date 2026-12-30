using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Ayrport.Domain.Access;
using Jagveer.Platform.Contracts;

namespace Ayrport.Tests.Api;

public sealed class NativePublicationTests
{
    [Fact]
    public void Editions_are_bounded_data_and_never_web_packages()
    {
        var poem = new EditionInput { Text = "  مساء\n\n   <foo>\té", Direction = "rtl" };
        Assert.Null(poem.Validate("poem"));
        Assert.Equal(poem.Text, NativeEdition.Read(NativeEdition.Create(poem, []).Serialize())?.Text);
        Assert.NotNull((poem with { Text = new string('é', 32769) }).Validate("poem"));
        Assert.NotNull((poem with { Text = "a\0b" }).Validate("poem"));
        Assert.NotNull((poem with { Excerpt = "other" }).Validate("poem"));
        Assert.NotNull((poem with { AudioId = Guid.NewGuid() }).Validate("poem"));
        Assert.NotNull(poem.Validate("track"));
        foreach (var kind in new[] { "image", "track", "poem" })
        {
            Assert.True(PublicationKinds.Valid(kind, WorkMetadata.Of(kind, "M")));
            Assert.False(PublicationKinds.Valid(kind, null));
            Assert.False(PublicationKinds.Valid(kind, WorkMetadata.Of("story", "M")));
            Assert.Throws<PackageRejectedException>(() => PackageDeclarations.Web.RequireCompatible(kind));
        }
    }

    [Fact]
    public void Existing_graphic_editions_remain_static_WebP_without_a_migration()
    {
        var edition = NativeEdition.Read("""
            {"schemaVersion":1,"suitability":"general","images":[
              {"id":"ede772c9-0ac6-4a8f-b789-65dfaff3f2e4","altText":"A blue square"}
            ]}
            """);
        var file = Assert.Single(edition!.Images);
        Assert.Equal("image/webp", file.MediaType);
        Assert.False(file.Animated);
        Assert.Equal("graphics", PublicationKinds.PagePath("image"));
    }

    private static async Task<JsonElement> Body(HttpResponseMessage result)
    {
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());
        return await result.Content.ReadFromJsonAsync<JsonElement>();
    }

    [PostgresFact]
    public async Task A_journal_keeps_its_editions_without_a_processor_or_game_host()
    {
        await using var people = await TeamPeople.CreateAsync((connection, subject, claims) =>
            new AyrportApiFactory(new()
            {
                ["ConnectionStrings:Database"] = connection, ["Storage:Mode"] = "disabled",
                ["Processing:Mode"] = "disabled", ["GameDelivery:Enabled"] = "false",
                ["Catalog:EnabledKinds:0"] = "poem"
            }, configure: builder => builder.UseTestSubject(subject, claims)));
        using var editor = people.As("editor");
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("journal", "editor");
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var path = $"/api/workspaces/{workspace}/games";
        var draft = new
        {
            title = "Evening", description = "Short poem", slug = "evening", kind = "poem", work = new { author = "M", language = "ar", credits = "To N" }
        };
        var id = (await Body(await editor.PostAsJsonAsync(path, draft))).GetProperty("id").GetGuid();
        var studio = $"{path}/{id}";
        var read = $"/api/works/{id}";
        var editions = studio + "/editions";
        Assert.Single((await editor.GetFromJsonAsync<ListPage<JsonElement>>(path))!.Items);
        async Task<string> Token() => (await editor.GetFromJsonAsync<JsonElement>(studio)).GetProperty("stateToken").GetString()!;
        var poem = new { direction = "rtl", text = "  مساء\n\n  <script>x</script>" };
        var first = (await Body(await editor.PostAsJsonAsync(editions, poem))).GetProperty("releaseId").GetGuid();
        // While it is a draft, its newest version is the one that goes live.
        Assert.Equal(first, (await editor.GetFromJsonAsync<JsonElement>(studio)).GetProperty("activeReleaseId").GetGuid());
        var preview = $"{read}?preview=true&releaseId={first}";
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(preview)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(read)).StatusCode);
        Assert.Equal(poem.text, (await editor.GetFromJsonAsync<JsonElement>(preview)).GetProperty("edition").GetProperty("text").GetString());
        await Body(await editor.PutAsJsonAsync(studio, new { draft.title, draft.description, audience = "Public", stateToken = await Token() }));
        var row = await db.Games.AsNoTracking().SingleAsync(g => g.Id == id);
        var publication = studio + "/publication";
        // What isn't published isn't counted, and the page isn't told.
        async Task Open(HttpClient reader, object? body = null, HttpStatusCode answer = HttpStatusCode.NoContent) =>
            Assert.Equal(answer, (await reader.PostAsJsonAsync(read + "/opens", body ?? new { source = "example.com", device = "phone" })).StatusCode);
        await Open(editor);
        await Body(await editor.PutAsJsonAsync(publication, PublicationBody.For(row)));
        await Open(guest);
        await Open(guest, new { });
        await Open(editor, new { source = "here", device = "computer" });
        await Open(guest, new { device = "fridge" }, HttpStatusCode.BadRequest);
        var stats = await editor.GetFromJsonAsync<JsonElement>(studio + "/stats");
        Assert.Equal((3, 1, 1), (stats.GetProperty("plays").GetInt32(), stats.GetProperty("signedInPlays").GetInt32(), stats.GetProperty("players").GetInt32()));
        Assert.Equal(["example.com", "here", null], stats.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("name").GetString())
            .OrderBy(name => name is null).ThenBy(name => name));
        Assert.Equal((first, 3), (stats.GetProperty("releases")[0].GetProperty("releaseId").GetGuid(), stats.GetProperty("releases")[0].GetProperty("plays").GetInt32()));
        Assert.False(await db.PlayerRecentGames.AnyAsync());
        var second = (await Body(await editor.PostAsJsonAsync(editions, poem with { text = "new" })))
            .GetProperty("releaseId").GetGuid();
        Assert.NotEqual(first, second);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"{read}?releaseId={second}")).StatusCode);
        using var live = await guest.GetAsync(read);
        var shown = await Body(live);
        Assert.Equal(first, shown.GetProperty("releaseId").GetGuid());
        Assert.Equal(("M", "ar"), (shown.GetProperty("work").GetProperty("author").GetString(), shown.GetProperty("work").GetProperty("language").GetString()));
        // Who made it belongs to the title: a change is live without a new version, and every version shows it.
        await Body(await editor.PutAsJsonAsync(studio, new
        {
            draft.title, draft.description, audience = "Public", work = draft.work with { author = "Mira" }, tags = new[] { "dusk" },
            suitability = "general", contentNotes = "Grief", stateToken = await Token()
        }));
        shown = await guest.GetFromJsonAsync<JsonElement>(read);
        Assert.Equal((first, "Mira", "dusk", "Grief"), (shown.GetProperty("releaseId").GetGuid(),
            shown.GetProperty("work").GetProperty("author").GetString(), shown.GetProperty("tags")[0].GetString(), shown.GetProperty("contentNotes").GetString()));
        Assert.DoesNotContain("<script>", await live.Content.ReadAsStringAsync());
        Assert.True(live.Headers.CacheControl?.NoStore);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/games/{id}")).StatusCode);
        Assert.Equal(2, await db.GameReleases.CountAsync(r => r.GameId == id && r.NativeBytes > 0));
        Assert.Equal(await db.GameReleases.SumAsync(r => r.NativeBytes),
            await RetainedStorage.UsedBytesAsync(db, workspace, default));
        var activate = await editor.PutAsJsonAsync(studio + "/active-release", new { releaseId = second, stateToken = await Token() });
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
        Assert.Equal(second, (await guest.GetFromJsonAsync<JsonElement>(read)).GetProperty("releaseId").GetGuid());
        await Body(await editor.PutAsJsonAsync(publication, new { published = false }));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(read)).StatusCode);
        var exportPath = $"{editions}/{first}/export";
        // A second host on the same data no longer enables poetry.
        await using var disabled = new AyrportApiFactory(new()
        {
            ["ConnectionStrings:Database"] = people.ConnectionString, ["Catalog:EnabledKinds:0"] = "game"
        }, configure: builder => builder.UseTestSubject("editor")) { Accounts = people.Accounts };
        using var disabledEditor = disabled.CreateClient();
        using var viewer = people.As("reader");
        people.Accounts.Join(workspace, "reader", WorkspaceRole.Viewer);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync(exportPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await disabledEditor.GetAsync(preview)).StatusCode);
        using var export = await disabledEditor.GetAsync(exportPath);
        var document = await Body(export);
        Assert.Equal("attachment", export.Content.Headers.ContentDisposition?.DispositionType);
        Assert.True(export.Headers.CacheControl?.NoStore);
        Assert.Equal(poem.text, document.GetProperty("edition").GetProperty("text").GetString());
        Assert.Equal("Mira", document.GetProperty("work").GetProperty("author").GetString());
        Assert.False(document.TryGetProperty("stateToken", out _));
        Assert.False(document.TryGetProperty("workspaceId", out _));
        (await editor.DeleteAsync($"{studio}/releases/{first}")).EnsureSuccessStatusCode();
        var removed = await db.GameReleases.AsNoTracking().SingleAsync(r => r.Id == first);
        Assert.Null(removed.NativeJson);
        Assert.Equal(0, removed.NativeBytes);
        Assert.Equal(HttpStatusCode.NotFound, (await disabledEditor.GetAsync(exportPath)).StatusCode);
    }

    [PostgresFact]
    public async Task Gallery_only_serves_images_in_the_active_edition_and_withdraws_existing_links()
    {
        await using var api = await GameMediaApi.StartAsync(native: true);
        var path = $"/api/workspaces/{api.WorkspaceId}/games";
        Task<HttpResponseMessage> Send(HttpMethod method, string url, object data) =>
            api.SendAsync(method, url, GameMediaApi.Owner, JsonContent.Create(data));
        var draft = new { title = "Dawn", slug = "dawn", kind = "image", description = "Morning" };
        var id = (await Body(await Send(HttpMethod.Post, path, draft))).GetProperty("id").GetGuid();
        var studio = $"{path}/{id}";
        var portrait = await api.ReadyImageAsync(id, "illustration", TestImages.Png(400, 800));

        var vector = await api.ReadyImageAsync(id, "illustration", VectorGraphicTests.Mobile, "Clouds drift");
        var media = await Body(await api.GetAsync($"{studio}/media/{vector}", GameMediaApi.Owner));
        var files = media.GetProperty("image").GetProperty("renditions");
        Assert.Equal("image/svg+xml", files.GetProperty("full").GetProperty("mediaType").GetString());
        Assert.True(files.GetProperty("full").GetProperty("animated").GetBoolean());
        Assert.False(files.GetProperty("preview").GetProperty("animated").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/works/{id}/images/{vector}/full", null)).StatusCode);

        string Token(GameRecord g) => GameExpectation.From(g).Token(g.Id);
        var data = new { mediaIds = new[] { portrait, vector },
            coverIndex = 1, allowDownload = true };
        var release = (await Body(await Send(HttpMethod.Post, studio + "/editions", data))).GetProperty("releaseId").GetGuid();
        await Body(await Send(HttpMethod.Put, studio, new { draft.title, draft.description, audience = "Public", stateToken = Token(await api.GameAsync(id)) }));
        await Body(await Send(HttpMethod.Put, studio + "/publication", PublicationBody.For(await api.GameAsync(id))));
        var published = await api.GameAsync(id);
        var unlisted = await api.ReadyImageAsync(id, "illustration", altText: "");
        // It can be described once it is here, and a version needs that.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(HttpMethod.Post, studio + "/editions", new { mediaIds = new[] { unlisted } })).StatusCode);
        Assert.Equal(published.MetadataRevision, (await api.GameAsync(id)).MetadataRevision);
        string Image(Guid image) => $"/api/works/{id}/images/{image}/full?releaseId={release}";
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(Image(unlisted), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/games/{id}/media/{unlisted}/full", null)).StatusCode);
        using var visible = await api.GetAsync(Image(portrait), null);
        Assert.Equal(HttpStatusCode.OK, visible.StatusCode);
        Assert.True(visible.Headers.CacheControl?.NoStore);
        using var bitmap = SkiaSharp.SKBitmap.Decode(await visible.Content.ReadAsByteArrayAsync());
        Assert.Equal(2 * bitmap.Width, bitmap.Height);
        var work = await Body(await api.GetAsync($"/api/works/{id}", null));
        var graphics = work.GetProperty("images");
        Assert.Equal(2, graphics.GetArrayLength());
        Assert.Equal(portrait, graphics[0].GetProperty("id").GetGuid());
        Assert.False(graphics[0].GetProperty("animated").GetBoolean());
        Assert.Equal(vector, graphics[1].GetProperty("id").GetGuid());
        Assert.True(graphics[1].GetProperty("animated").GetBoolean());
        Assert.Equal("image/svg+xml", graphics[1].GetProperty("mediaType").GetString());
        Assert.Equal(Image(vector), graphics[1].GetProperty("fullUrl").GetString());
        var list = await Body(await api.GetAsync("/api/works?kind=image&q=Graphics", null));
        var card = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.True(card.GetProperty("animated").GetBoolean());
        Assert.Equal(2, card.GetProperty("fileCount").GetInt32());
        Assert.Equal(graphics[1].GetProperty("previewUrl").GetString(), card.GetProperty("coverUrl").GetString());
        using var preview = await api.GetAsync(card.GetProperty("coverUrl").GetString()!, null);
        Assert.Equal("image/webp", preview.Content.Headers.ContentType?.MediaType);
        using var drawing = await api.GetAsync(Image(vector), null);
        Assert.Equal("image/svg+xml", drawing.Content.Headers.ContentType?.MediaType);
        Assert.True(drawing.Headers.CacheControl?.NoStore);
        Assert.Contains("nosniff", drawing.Headers.GetValues("X-Content-Type-Options"));
        Assert.Contains("sandbox", drawing.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("<animateTransform", await drawing.Content.ReadAsStringAsync());
        using var head = await api.SendAsync(HttpMethod.Head, Image(vector), null);
        Assert.Equal("image/svg+xml", head.Content.Headers.ContentType?.MediaType);
        Assert.Equal(drawing.Content.Headers.ContentLength, head.Content.Headers.ContentLength);
        using var download = await api.GetAsync(Image(vector) + "&download=true", null);
        Assert.EndsWith(".svg", download.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        // Where it is for sale, everyone sees its cover, small. The rest takes the purchase.
        await using (var shop = api.KeyServer(settings: new()
            { ["Catalog:EnabledKinds:0"] = "image", [$"Commerce:Resources:{id}"] = "dawn" }))
        {
            using var visitor = shop.CreateClient();
            var locked = await Body(await visitor.GetAsync($"/api/works/{id}"));
            var cover = Assert.Single(locked.GetProperty("images").EnumerateArray());
            Assert.Equal(vector, cover.GetProperty("id").GetGuid());
            Assert.Equal(cover.GetProperty("previewUrl").GetString(), cover.GetProperty("fullUrl").GetString());
            Assert.Equal(2, locked.GetProperty("fileCount").GetInt32());
            Assert.False(locked.GetProperty("edition").GetProperty("allowDownload").GetBoolean());
            Assert.Contains("resource=dawn", locked.GetProperty("purchase").GetProperty("url").GetString());
            // Seeing the offer isn't seeing the graphic.
            Assert.Equal(HttpStatusCode.NoContent, (await visitor.PostAsJsonAsync($"/api/works/{id}/opens", new { })).StatusCode);
            Assert.Equal(0, (await Body(await api.GetAsync(studio + "/stats", GameMediaApi.Owner))).GetProperty("allTimePlays").GetInt32());
            foreach (var small in new[] { "/preview", "/thumb" })
                Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync(Image(vector).Replace("/full", small))).StatusCode);
            foreach (var kept in new[] { Image(vector), Image(vector) + "&download=true", Image(portrait), Image(portrait).Replace("/full", "/preview") })
                Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync(kept)).StatusCode);
        }
        await Body(await Send(HttpMethod.Put, studio + "/publication", new { published = false }));
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(Image(portrait), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(Image(vector), null)).StatusCode);
    }
}
