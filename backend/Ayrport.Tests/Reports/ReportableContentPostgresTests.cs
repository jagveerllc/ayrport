using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Reports;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Api;
using Ayrport.Tests.Retention;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Ayrport.Tests.Retention.RetentionApi;

namespace Ayrport.Tests.Reports;

/// <summary>What Ayrport gives Support when an item is reported, and how moderation changes its visibility.</summary>
public sealed class ReportableContentPostgresTests
{
    private const string Author = "sub-author";
    private const string Reader = "sub-reader";

    private sealed class Admission : IPlayerAdmission
    {
        public bool Active { get; set; } = true;
        public Task<bool> AdmittedAsync(string? subject, CancellationToken ct) => Task.FromResult(Active && subject == Reader);
    }

    [PostgresFact]
    public async Task Support_lookup_rechecks_instance_admission_for_collections_as_well_as_titles()
    {
        await using var api = await StartAsync();
        var (work, _, reply, collection) = await SeedAsync(api);
        await using var scope = api.Services.CreateAsyncScope();
        var admission = new Admission();
        var copies = ActivatorUtilities.CreateInstance<ReportableContent>(scope.ServiceProvider, admission);
        Assert.NotNull(await copies.CopyAsync("collection", collection.ToString(), Reader, default));
        admission.Active = false;
        foreach (var (kind, item) in new[] { ("collection", collection), ("title", work), ("comment", reply) })
            Assert.Null(await copies.CopyAsync(kind, item.ToString(), Reader, default));
    }

    [PostgresFact]
    public async Task A_report_copies_what_the_person_sees()
    {
        await using var api = await StartAsync();
        var (work, comment, reply, collection) = await SeedAsync(api);

        var title = (await CopyAsync(api, "title", work))!;
        Assert.Equal(($"http://app.ayrport.localhost:4200/artifacts/{work}", api.WorkspaceId, "Retained"),
            (title.Url, title.Author!.WorkspaceId, title.Title));
        Assert.Contains("A game", title.Text);
        Assert.DoesNotContain("Paid bytes", title.Text);
        Assert.Empty(title.Images);
        Assert.Null(title.Context);

        var answer = (await CopyAsync(api, "comment", reply))!;
        Assert.Equal((Author, "Because."), (answer.Author!.Sub, answer.Text));
        Assert.Contains("Retained", answer.Context);
        Assert.Contains("Why?", answer.Context);

        var shelf = (await CopyAsync(api, "collection", collection))!;
        Assert.Equal((Author, "Quiet games"), (shelf.Author!.Sub, shelf.Title));
        Assert.Contains("For the evening", shelf.Text);

        // A title that changed is another version of it; one that didn't is the same.
        Assert.Equal(title.Version, (await CopyAsync(api, "title", work))!.Version);
        await api.DbAsync(db => db.Works.Where(g => g.Id == work)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.LiveMetadataRevision, g => g.LiveMetadataRevision + 1)
                .SetProperty(g => g.LiveSupportUrl, "https://shop.example.com/")));
        var changed = (await CopyAsync(api, "title", work))!;
        Assert.NotEqual(title.Version, changed.Version);
        Assert.Contains("https://shop.example.com/", changed.Text);

        // Nothing that the person can't see, or that isn't there.
        await api.DbAsync(db => db.Works.Where(g => g.Id == work)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.Audience, WorkAudience.Private)));
        Assert.Null(await CopyAsync(api, "title", work));
        Assert.Null(await CopyAsync(api, "comment", comment));
        Assert.Null(await CopyAsync(api, "collection", Guid.NewGuid()));
        Assert.Null(await CopyAsync(api, "achievement", work));
    }

    [PostgresFact]
    public async Task A_reported_title_comes_with_the_first_pictures_of_its_page()
    {
        await using var api = await StartAsync();
        var (work, _, _, _) = await SeedAsync(api);
        for (var place = 0; place < 6; place++)
        {
            var image = await api.ImageAsync(work);
            await File.WriteAllBytesAsync(Path.Combine(api.Root, "media", image.ToString("N"), "preview.webp"), [(byte)place]);
            await api.DbAsync(async db =>
            {
                db.WorkMediaRenditions.Add(new WorkMediaRenditionRecord
                {
                    MediaId = image, Name = "preview", Width = 64, Height = 36, Bytes = 1, Sha256 = new string('e', 64)
                });
                await db.SaveChangesAsync();
                // The first one is a draft that its page doesn't show yet.
                await db.WorkMedia.Where(m => m.Id == image).ExecuteUpdateAsync(set => set.SetProperty(m => m.Position, place)
                    .SetProperty(m => m.IsLive, place > 0).SetProperty(m => m.LiveKind, m => m.Kind)
                    .SetProperty(m => m.LivePosition, place).SetProperty(m => m.LiveAltText, m => m.AltText));
            });
        }

        var report = (await CopyAsync(api, "title", work))!;
        Assert.Equal([1, 2, 3, 4], report.Images.Select(picture => Assert.Single(picture.Data)));
    }

    [PostgresFact]
    public async Task A_release_without_an_artifact_cannot_supply_report_evidence_or_a_public_card()
    {
        await using var api = await StartAsync(new() { ["Features:discovery"] = "true", ["Features:delivery"] = "true" });
        var (work, _, reply, _) = await SeedAsync(api);
        await using var scope = api.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IWorkCatalog>();
        var image = await api.ImageAsync(work);
        await api.DbAsync(db => db.WorkMedia.Where(m => m.Id == image).ExecuteUpdateAsync(set => set
            .SetProperty(m => m.IsLive, true).SetProperty(m => m.LiveKind, m => m.Kind)
            .SetProperty(m => m.LiveAltText, m => m.AltText)));
        var path = $"/api/works/{work}";
        var picture = $"{path}/media/{image}/full";
        async Task<SelectionCandidate> CandidateAsync() =>
            Assert.Single(await api.DbAsync(db => new TitleSelections(db).ListAsync(null, "", null, 10, default)));

        Assert.True((await CandidateAsync()).Work.HasValidatedRelease);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(path, Reader)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(path + "?preview=true", Owner)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(picture, Reader)).StatusCode);
        Assert.NotNull(await CopyAsync(api, "title", work));
        Assert.NotNull(await CopyAsync(api, "comment", reply));
        Assert.NotNull((await catalog.ResolveAsync([work], Reader))[work].Artifact);

        await api.DbAsync(db => db.WorkReleases.Where(r => r.WorkId == work)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ArtifactJson, (string?)null)));
        Assert.False((await CandidateAsync()).Work.HasValidatedRelease);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(path, Reader)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(path + "?preview=true", Owner)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(picture, Reader)).StatusCode);
        Assert.Null(await CopyAsync(api, "title", work));
        Assert.Null(await CopyAsync(api, "comment", reply));
        Assert.Empty(await catalog.ResolveAsync([work], Reader));
        Assert.Empty(await catalog.OpenAsync([work], Reader));
        Assert.Null(await catalog.FindOpenAsync(work));
        Assert.Empty(await catalog.ListPublicAsync(10));

        // Losing a release leaves the creator's private listing editable.
        await api.DbAsync(db => db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(set => set
            .SetProperty(g => g.IsPublished, false).SetProperty(g => g.ActiveReleaseId, (Guid?)null)));
        Assert.Equal("Retained", (await JsonAsync(api, api.Studio(work), Owner)).GetProperty("title").GetString());
    }

    [PostgresFact]
    public async Task Artifact_evidence_uses_only_current_approved_previews_and_never_includes_files()
    {
        await using var api = await StartAsync();
        var (work, _, reply, _) = await SeedAsync(api);
        var (release, slot, digest) = await api.DbAsync(db => ApprovedPreview.SeedAsync(db, work));
        await api.DbAsync(db => db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(set => set
            .SetProperty(g => g.CreatorProduct, "ayrport")
            .SetProperty(g => g.CreatorSale, true)
            .SetProperty(g => g.CreatorPrice, 500L)));
        var first = (await CopyAsync(api, "title", work))!;
        Assert.EndsWith($"/artifacts/{work}", first.Url);
        Assert.Equal(first.Url, (await CopyAsync(api, "comment", reply))!.Url);
        Assert.Contains(release.ToString(), first.Text);
        Assert.Contains("general", first.Text);
        Assert.Contains(digest, first.Text);
        Assert.DoesNotContain("Private revision", first.Text);
        Assert.DoesNotContain("Paid bytes", first.Text);
        Assert.DoesNotContain("index.html", first.Text);
        Assert.Empty(first.Images);

        await api.DbAsync(db => db.PreviewRevisions.Where(r => r.PreviewId == slot)
            .ExecuteUpdateAsync(q => q.SetProperty(r => r.Sha256, new string('e', 64))));
        var stale = (await CopyAsync(api, "title", work))!;
        Assert.NotEqual(first.Version, stale.Version);
        Assert.DoesNotContain(digest, stale.Text);
        Assert.DoesNotContain(new string('e', 64), stale.Text);
        Assert.Contains("none", stale.Text);

        await api.Services.DecideAsync("title", work, hidden: true);
        Assert.Null(await CopyAsync(api, "title", work));
        Assert.Null(await CopyAsync(api, "comment", reply));
        await api.Services.DecideAsync("title", work, hidden: false);
        Assert.Equal(stale.Version, (await CopyAsync(api, "title", work))!.Version);
    }

    [PostgresFact]
    public async Task A_remix_report_keeps_only_public_credit_and_source_references_after_retirement()
    {
        await using var api = await StartAsync();
        var (work, _, _, _) = await SeedAsync(api);
        await api.DbAsync(db => AcceptedRemix.AddAsync(db, work, api.WorkspaceId));
        var copy = await api.DbAsync(db => db.RemixCopies.SingleAsync(c => c.WorkId == work));
        var release = await api.DbAsync(db => db.WorkReleases.Where(r => r.WorkId == work).Select(r => r.Id).SingleAsync());
        var report = (await CopyAsync(api, "title", work))!;

        Assert.True(await api.DbAsync(db => new WorkRetirement(db).RetireAsync(work, api.Clock.GetUtcNow())));
        Assert.False(await api.DbAsync(db => db.RemixCopies.AnyAsync(c => c.WorkId == work)));
        Assert.Null(await CopyAsync(api, "title", work));
        Assert.Equal($"Remix of title {copy.SourceWorkId}, release {copy.ReleaseId}.\nOriginal creator · {copy.Credit}",
            report.Context);
        Assert.Equal($"Release {release:D} · general · approved previews (SHA-256) none\nA game", report.Text);
    }

    [PostgresFact]
    public async Task A_hidden_title_is_gone_for_players_and_comes_back_as_it_was()
    {
        await using var api = await StartAsync();
        var (work, _, _, _) = await SeedAsync(api);

        await api.Services.DecideAsync("title", work, hidden: true);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/works/{work}", Reader)).StatusCode);
        Assert.Null(await CopyAsync(api, "title", work));
        var studio = await JsonAsync(api, api.Studio(work), Owner);
        Assert.True(studio.GetProperty("isHidden").GetBoolean());
        Assert.True(studio.GetProperty("isPublished").GetBoolean());

        await api.Services.DecideAsync("title", work, hidden: false);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"/api/works/{work}", Reader)).StatusCode);
        Assert.False((await JsonAsync(api, api.Studio(work), Owner)).GetProperty("isHidden").GetBoolean());
    }

    [PostgresFact]
    public async Task Only_its_author_still_sees_a_hidden_comment_or_collection_and_both_say_so()
    {
        await using var api = await StartAsync();
        var (work, _, reply, collection) = await SeedAsync(api);
        var replies = await RepliesPathAsync(api, work);
        var shelf = $"/api/collections/{collection}";

        await api.Services.DecideAsync("comment", reply, hidden: true);
        await api.Services.DecideAsync("collection", collection, hidden: true);

        var mine = Assert.Single((await JsonAsync(api, replies, Author)).GetProperty("items").EnumerateArray());
        Assert.Equal(("Because.", true), (mine.GetProperty("text").GetString(), mine.GetProperty("hidden").GetBoolean()));
        Assert.Empty((await JsonAsync(api, replies, Reader)).GetProperty("items").EnumerateArray());
        Assert.True((await JsonAsync(api, shelf, Author)).GetProperty("hidden").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(shelf, Reader)).StatusCode);

        await api.Services.DecideAsync("comment", reply, hidden: false);
        await api.Services.DecideAsync("collection", collection, hidden: false);
        Assert.Single((await JsonAsync(api, replies, Reader)).GetProperty("items").EnumerateArray());
        Assert.False((await JsonAsync(api, shelf, Reader)).GetProperty("hidden").GetBoolean());
    }

    [PostgresFact]
    public async Task Hiding_a_person_or_a_team_hides_everything_public_that_they_made()
    {
        await using var api = await StartAsync();
        var (work, _, reply, collection) = await SeedAsync(api);
        var replies = await RepliesPathAsync(api, work);

        var author = api.Accounts.Personal(Author);
        await api.DbAsync(db => db.HideAsync(author));
        Assert.Empty((await JsonAsync(api, replies, Reader)).GetProperty("items").EnumerateArray());
        Assert.Null(await CopyAsync(api, "comment", reply));
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/collections/{collection}", Reader)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"/api/works/{work}", Reader)).StatusCode);

        await api.DbAsync(db => db.HideAsync(author, hidden: false));
        Assert.Single((await JsonAsync(api, replies, Reader)).GetProperty("items").EnumerateArray());

        await api.DbAsync(db => db.HideAsync(api.WorkspaceId));
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/works/{work}", Reader)).StatusCode);

        // Nothing new goes public, but the team can still share with itself.
        await api.DbAsync(db => db.Works.Where(g => g.Id == work)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.IsPublished, false)));
        var refused = await PublishAsync(api, work);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("profile-hidden", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        await api.DbAsync(db => db.Works.Where(g => g.Id == work)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.Audience, WorkAudience.Team)));
        Assert.Equal(HttpStatusCode.OK, (await PublishAsync(api, work)).StatusCode);
    }

    private static async Task<HttpResponseMessage> PublishAsync(RetentionApi api, Guid work)
    {
        var shown = await api.DbAsync(db => db.Works.AsNoTracking().SingleAsync(g => g.Id == work));
        return await api.SendAsync(HttpMethod.Put, api.Studio(work) + "/publication", RetentionApi.Owner,
            JsonContent.Create(PublicationBody.For(shown)));
    }

    private static async Task<(Guid Work, Guid Comment, Guid Reply, Guid Collection)> SeedAsync(RetentionApi api)
    {
        var (work, _) = await api.WorkAsync(("index.html", "Paid bytes"), ("ayrport-game.json", ArtifactOutput.DefaultManifest));
        var (comment, reply, collection) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var now = api.Clock.GetUtcNow();
        await api.DbAsync(async db =>
        {
            foreach (var person in new[] { Author, Reader })
                await db.KnowAsync(api.Accounts.Personal(person), person, api.Accounts.Handle(person));
            await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(set => set.SetProperty(g => g.Audience, WorkAudience.Public));
            db.Set<WorkComment>().AddRange(
                new WorkComment { WorkId = work, Id = comment, AuthorSubject = Reader, Body = "Why?", State = "visible", CreatedAt = now },
                new WorkComment
                {
                    WorkId = work, Id = reply, RootId = comment, ReplyToId = comment, AuthorSubject = Author, Body = "Because.",
                    State = "visible", CreatedAt = now.AddMinutes(1)
                });
            db.Set<ExhibitionRecord>().Add(new ExhibitionRecord
            {
                Id = collection, Owner = Author, Title = "Quiet games", Introduction = "For the evening",
                Visibility = CollectionVisibility.Public, Revision = 1, UpdatedAt = now
            });
            await db.SaveChangesAsync();
        });
        return (work, comment, reply, collection);
    }

    private static async Task<string> RepliesPathAsync(RetentionApi api, Guid work)
    {
        var root = await api.DbAsync(db => db.Set<WorkComment>().SingleAsync(c => c.WorkId == work && c.RootId == null));
        return $"/api/works/{work}/comments/{root.Id}/replies";
    }

    private static async Task<ReportedItem?> CopyAsync(RetentionApi api, string kind, Guid id)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IReportableContent>()
            .CopyAsync(kind, id.ToString(), Reader, CancellationToken.None);
    }

    private static async Task<JsonElement> JsonAsync(RetentionApi api, string path, string subject)
    {
        using var response = await api.GetAsync(path, subject);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
