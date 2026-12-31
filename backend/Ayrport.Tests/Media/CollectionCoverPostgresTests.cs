using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Media;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Accounts;
using MediatR;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Ayrport.Tests.Media.GameMediaApi;

namespace Ayrport.Tests.Media;

/// <summary>The picture that an owner uploads for a collection, from the upload to the files that go with it.</summary>
public sealed class CollectionCoverPostgresTests
{
    /// <summary>The API with people who have a handle: only they share something.</summary>
    private static async Task<GameMediaApi> OpenAsync()
    {
        var api = await StartAsync();
        foreach (var person in new[] { Owner, Stranger })
            await api.DbAsync(db => db.KnowAsync(api.Accounts.Personal(person), person, api.Accounts.Handle(person)));
        return api;
    }

    private static async Task<Guid> SaveAsync(GameMediaApi api, string visibility = "public", string subject = Owner)
    {
        var id = Guid.NewGuid();
        await ChangeAsync(api, id, visibility, 0, subject);
        return id;
    }

    private static async Task ChangeAsync(GameMediaApi api, Guid id, string visibility, int revision, string subject = Owner)
    {
        using var saved = await api.SendAsync(HttpMethod.Put, $"/api/collections/{id}", subject,
            JsonContent.Create(new { title = "Coast", visibility, revision, items = Array.Empty<object>() }));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }

    private static Task<HttpResponseMessage> UploadAsync(GameMediaApi api, Guid id, byte[] file, string? altText = "A lighthouse",
        string subject = Owner) =>
        api.SendAsync(HttpMethod.Put, $"/api/collections/{id}/cover", subject, Form(file, "", altText));

    private static async Task<JsonElement> ReadAsync(GameMediaApi api, Guid id, string? subject = Owner)
    {
        using var response = await api.GetAsync($"/api/collections/{id}", subject);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<string> ReadyAsync(GameMediaApi api, Guid id, byte[]? file = null)
    {
        using (var upload = await UploadAsync(api, id, file ?? TestImages.Png(1280, 720)))
            Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
        Assert.Equal(1, await api.ProcessAllAsync());
        return (await ReadAsync(api, id)).GetProperty("cover").GetProperty("url").GetString()!;
    }

    [PostgresFact]
    public async Task An_upload_becomes_the_cover_when_it_is_checked_and_replaces_the_one_before()
    {
        await using var api = await OpenAsync();
        var id = await SaveAsync(api);
        using (var upload = await UploadAsync(api, id, TestImages.Jpeg(1280, 720)))
        {
            Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
            Assert.Equal("Pending", (await upload.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        }
        var waiting = await ReadAsync(api, id);
        Assert.Equal((JsonValueKind.Null, "Pending"), (waiting.GetProperty("cover").ValueKind, waiting.GetProperty("upload").GetProperty("status").GetString()));
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(api, id, subject: null)).GetProperty("upload").ValueKind);
        // Another choice before the first is checked takes its place.
        var url = await ReadyAsync(api, id);
        var cover = await ReadAsync(api, id, subject: null);
        Assert.Equal((url, url.Replace("/preview", "/full"), "A lighthouse", true), (cover.GetProperty("cover").GetProperty("url").GetString(),
            cover.GetProperty("cover").GetProperty("fullUrl").GetString(), cover.GetProperty("cover").GetProperty("alt").GetString(),
            cover.GetProperty("cover").GetProperty("uploaded").GetBoolean()));
        Assert.Equal(1, cover.GetProperty("revision").GetInt64());
        await api.DbAsync(async db =>
        {
            var work = await PlayableGames.SeedAsync(db, api.Accounts.Personal(Owner), GameAudience.Public);
            await db.Set<ExhibitionRecord>().Where(c => c.Id == id).ExecuteUpdateAsync(set => set.SetProperty(c => c.WorkIds, new[] { work }));
        });
        using (var list = await api.GetAsync("/api/collections", null))
            Assert.Equal(url, (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items")[0].GetProperty("cover").GetProperty("url").GetString());
        using (var head = await api.GetAsync($"/api/pages/collections/{id}", null))
            Assert.Contains(url, await head.Content.ReadAsStringAsync());

        using (var bytes = await api.GetAsync(url, null))
        {
            Assert.Equal((HttpStatusCode.OK, "image/webp"), (bytes.StatusCode, bytes.Content.Headers.ContentType?.MediaType));
            Assert.Equal("public, max-age=300", bytes.Headers.CacheControl!.ToString());
        }
        // The next one replaces it only when it is ready, and one that can't be read never does.
        var damaged = TestImages.Png(1280, 720);
        Array.Clear(damaged, damaged.Length / 3, damaged.Length / 3);
        using (await UploadAsync(api, id, damaged)) await api.ProcessAllAsync();
        var kept = await ReadAsync(api, id);
        Assert.Equal((url, "Failed", "invalid-image"), (kept.GetProperty("cover").GetProperty("url").GetString(),
            kept.GetProperty("upload").GetProperty("status").GetString(), kept.GetProperty("upload").GetProperty("errorCode").GetString()));
        // Its owner saw that when they save the collection again.
        await ChangeAsync(api, id, "public", 1);
        kept = await ReadAsync(api, id);
        Assert.Equal((url, JsonValueKind.Null), (kept.GetProperty("cover").GetProperty("url").GetString(), kept.GetProperty("upload").ValueKind));
        var next = await ReadyAsync(api, id);
        Assert.NotEqual(url, next);
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(api, id)).GetProperty("upload").ValueKind);
        using (var old = await api.GetAsync(url, null)) Assert.Equal(HttpStatusCode.NotFound, old.StatusCode);
        Assert.Equal(3, await api.SweepAsync());
        using (var served = await api.GetAsync(next, null)) Assert.Equal(HttpStatusCode.OK, served.StatusCode);

        using (var reported = api.Services.CreateScope())
        {
            var copy = await reported.ServiceProvider.GetRequiredService<IReportableContent>().CopyAsync("collection", id.ToString(), Stranger, default);
            Assert.Single(copy!.Images!);
        }

        for (var again = 0; again < 2; again++)
            using (var removed = await api.SendAsync(HttpMethod.Delete, $"/api/collections/{id}/cover", Owner))
                Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(api, id)).GetProperty("cover").ValueKind);
    }

    [PostgresFact]
    public async Task Only_its_owner_changes_a_cover_and_only_who_may_open_the_collection_sees_it()
    {
        await using var api = await OpenAsync();
        var id = await SaveAsync(api, "private");
        using (var refused = await UploadAsync(api, id, TestImages.Png(1280, 720), subject: Stranger))
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        using (var refused = await api.SendAsync(HttpMethod.Delete, $"/api/collections/{id}/cover", Stranger))
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        using (var refused = await UploadAsync(api, Guid.NewGuid(), TestImages.Png(1280, 720)))
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        foreach (var (file, status, code) in new[]
                 {
                     ("<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray(), HttpStatusCode.UnsupportedMediaType, "unsupported-image"),
                     (TestImages.Png(200, 100), HttpStatusCode.UnprocessableEntity, "image-dimensions")
                 })
            using (var refused = await UploadAsync(api, id, file))
                await TeamPeople.AssertProblemAsync(refused, status, code);
        Assert.Empty(Directory.Exists(Path.Combine(api.Root, "media-sources")) ? Directory.GetFiles(Path.Combine(api.Root, "media-sources")) : []);

        var url = await ReadyAsync(api, id);
        async Task<(HttpStatusCode, string?)> SeeAsync(string? subject)
        {
            using var response = await api.GetAsync(url, subject);
            return (response.StatusCode, response.Headers.CacheControl?.ToString());
        }
        Assert.Equal((HttpStatusCode.OK, "no-store, private"), await SeeAsync(Owner));
        Assert.Equal(HttpStatusCode.NotFound, (await SeeAsync(Stranger)).Item1);
        Assert.Equal(HttpStatusCode.NotFound, (await SeeAsync(null)).Item1);
        await ChangeAsync(api, id, "unlisted", 1);
        Assert.Equal((HttpStatusCode.OK, "no-store, private"), await SeeAsync(null));
        await ChangeAsync(api, id, "public", 2);
        foreach (var reader in new[] { null, Owner, Stranger })
            Assert.Equal((HttpStatusCode.OK, "public, max-age=300"), await SeeAsync(reader));
        async Task HideOwnerAsync(bool hidden) => await api.DbAsync(db => db.Set<Profile>().Where(p => p.Sub == Owner)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Hidden, hidden)));
        await HideOwnerAsync(true);
        Assert.Equal(HttpStatusCode.NotFound, (await SeeAsync(null)).Item1);
        Assert.Equal((HttpStatusCode.OK, "no-store, private"), await SeeAsync(Owner));
        await HideOwnerAsync(false);
        await api.DbAsync(db => db.Set<ExhibitionRecord>().ExecuteUpdateAsync(set => set.SetProperty(c => c.HiddenAt, DateTimeOffset.UtcNow)));
        Assert.Equal(HttpStatusCode.NotFound, (await SeeAsync(null)).Item1);
        Assert.Equal((HttpStatusCode.OK, "no-store, private"), await SeeAsync(Owner));

        // Its files go with the collection, also those of an upload that is being checked at that moment.
        using (await UploadAsync(api, id, TestImages.Png(1280, 720))) { }
        using (var deleted = await api.SendAsync(HttpMethod.Delete, $"/api/collections/{id}", Owner))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(0, await api.ProcessAllAsync());
        Assert.Equal(2, await api.SweepAsync());
        Assert.Equal(0, await api.DbAsync(db => db.GameMedia.CountAsync()));
        Assert.Empty(Directory.EnumerateFiles(api.Root, "*", SearchOption.AllDirectories));
    }

    [PostgresFact]
    public async Task A_cover_whose_collection_is_gone_is_cleaned_up()
    {
        await using var api = await OpenAsync();
        var (gone, kept) = (await SaveAsync(api), await SaveAsync(api));
        await ReadyAsync(api, gone);
        var url = await ReadyAsync(api, kept);
        await api.DbAsync(db => db.Set<ExhibitionRecord>().Where(c => c.Id == gone).ExecuteDeleteAsync());
        Assert.Equal(1, await api.SweepAsync());
        using var served = await api.GetAsync(url, null);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
    }

    [PostgresFact]
    public async Task A_key_that_may_not_publish_gives_a_picture_only_to_a_private_collection()
    {
        await using var api = await OpenAsync();
        using var scope = api.Services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        foreach (var (visibility, outcome) in new[] { ("public", MediaOutcome.PublishRequired), ("unlisted", MediaOutcome.PublishRequired), ("private", MediaOutcome.Ok) })
        {
            var id = await SaveAsync(api, visibility);
            Assert.Equal(outcome, (await mediator.Send(new UploadCollectionCoverCommand(Owner, id, "", TestImages.Png(1280, 720), PrivateOnly: true))).Outcome);
            Assert.Equal(outcome, await mediator.Send(new RemoveCollectionCoverCommand(Owner, id, PrivateOnly: true)));
        }
    }

    [PostgresFact]
    public async Task The_owner_of_covers_takes_turns_with_the_workspaces()
    {
        await using var api = await OpenAsync();
        var game = await api.CreateGameAsync(Domain.Access.GameAudience.Private, published: false);
        foreach (var _ in new int[3]) using (await api.UploadAsync(game, TestImages.Png(640, 360))) { }
        foreach (var _ in new int[2]) using (await UploadAsync(api, await SaveAsync(api, "private"), TestImages.Png(640, 360))) { }
        var turns = await api.DbAsync(db => ProcessingTurns.NextAsync(db, tracks: false, waiting: 4, CancellationToken.None));
        var covers = await api.DbAsync(db => db.GameMedia.Where(m => m.Kind == GameMediaKind.Cover).Select(m => m.Id).ToListAsync());
        Assert.Equal([false, true, false, true], turns.Select(turn => covers.Contains(turn.Id)));
    }
}
