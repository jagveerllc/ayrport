using System.Security.Cryptography;
using Ayrport.Application.Delivery;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Ayrport.Tests.Publishing;

public sealed class ArtifactSalePolicyTests
{
    private static ProcessedFile File(string path, char hash) => new(path, 10, new string(hash, 64));
    private static readonly ProcessedFile Entry = File("index.html", 'b');
    private static readonly ArtifactPreview Start = new("start", "continue", "First page", 15, RouteId: "opening");
    private static readonly ArtifactPreview Clip = new("short", "clip", "A few notes", 10);
    private static readonly ArtifactPreview Cover = new("front", "view", "Cover", 10);
    private static readonly ArtifactProfile Work = new("play", ["game"], [], [], []);
    private static string? Issue(ArtifactProfile profile, IReadOnlyList<ProcessedFile> files) =>
        ArtifactSalePolicy.OfferingIssue(profile, files, digest => digest == new string('9', 64));

    [Fact]
    public void A_work_can_omit_challenges_but_each_one_present_is_independent()
    {
        Assert.Null(Issue(Work, [Entry]));
        var challenge = Work with { Previews = [new("run", "challenge", "Run", 10, "Cross the line")] };
        var files = new[] { Entry, File("previews/run/index.html", 'c'), File("theme.css", 'd'),
            File("previews/run/theme.css", 'd') };
        Assert.NotNull(Issue(challenge, [Entry]));
        Assert.Null(Issue(challenge, files));
        Assert.NotNull(Issue(challenge, [..files, File("previews/run/copy.txt", 'b')]));
        Assert.NotNull(Issue(Work, files));
    }

    [Theory]
    [InlineData("game.js")]
    [InlineData("game.mjs")]
    [InlineData("engine.wasm")]
    public void A_second_engine_file_never_authorizes_a_renamed_copy_of_executable_content(string executable)
    {
        var challenge = Work with { Previews = [new("run", "challenge", "Run", 10, "Cross the line")] };
        var files = new[] { Entry, File("previews/run/index.html", 'c'), File("index.pck", 'd'),
            File(executable, 'e') };
        Assert.Null(Issue(challenge, [..files, File("previews/run/demo.js", 'f')]));
        Assert.NotNull(Issue(challenge, [..files, File("previews/run/copy.css", 'e')]));
    }

    [Fact]
    public void A_free_challenge_of_a_paid_work_shares_the_operators_engine_styles_and_fonts_only()
    {
        var files = new[] { Entry, File("previews/run/index.html", 'c'), File("index.wasm", '9'), File("theme.css", 'd'),
            File("text.woff2", 'e'), File("index.pck", 'f'), File("own-engine.wasm", '8') };
        ArtifactProfile Sharing(params string[] shared) => Work with
        {
            Previews = [new("run", "challenge", "Run", 10, "Cross the line", Shared: shared)]
        };
        Assert.Null(Issue(Sharing("index.wasm", "theme.css", "text.woff2"), files));
        Assert.NotNull(Issue(Sharing("index.wasm", "index.pck"), files));
        Assert.NotNull(Issue(Sharing("own-engine.wasm"), files));
        // The same goes for a copy in the preview's folder.
        Assert.Null(Issue(Sharing("theme.css"), [..files, File("previews/run/index.wasm", '9')]));
        Assert.NotNull(Issue(Sharing("theme.css"), [..files, File("previews/run/index.pck", 'f')]));
    }

    [Theory]
    [InlineData("sdk/javascript/ayrport.v2.js")]
    [InlineData("sdk/godot/addons/ayrport/web/ayrport.v2.js")]
    [InlineData("sdk/godot/addons/ayrport/web/ayrport-godot.v2.js")]
    public void A_free_challenge_of_a_paid_work_has_the_sdk_that_ayrport_published(string sdk)
    {
        var name = Path.GetFileName(sdk);
        var published = new ProcessedFile(name, 10, Convert.ToHexStringLower(SHA256.HashData(System.IO.File.ReadAllBytes(Path.Combine(Repository.Root, sdk)))));
        var files = new[] { Entry, File("previews/run/index.html", 'c'), published, File("lib/" + name, 'd') };
        ArtifactProfile Sharing(params string[] shared) => Work with
        {
            Previews = [new("run", "challenge", "Run", 10, "Cross the line", Shared: shared)]
        };
        Assert.Null(Issue(Sharing(name), files));
        Assert.Null(Issue(Sharing(), [.. files, published with { Path = "previews/run/" + name }]));
        // Another file with its name is the maker's.
        Assert.NotNull(Issue(Sharing("lib/" + name), files));
    }

    [Fact]
    public void Literature_keeps_a_protected_remainder_and_does_not_force_a_poem_excerpt()
    {
        var poem = new ArtifactProfile("read", ["poem"], [], [], []);
        Assert.Null(Issue(poem, [Entry]));
        var story = poem with { Categories = ["poem", "story"], Routes = ["opening", "ending"] };
        Assert.NotNull(Issue(story, [Entry]));
        story = story with { Previews = [Start] };
        var files = new[] { Entry, File("previews/start/index.html", 'c') };
        Assert.Null(Issue(story, files));
        var all = story with { Previews = [Start, Start with { Slug = "finish", RouteId = "ending" }] };
        Assert.NotNull(Issue(all, [..files, File("previews/finish/index.html", 'd')]));
        Assert.NotNull(Issue(story,
            [..files, File("text.js", 'd'), File("previews/start/part.js", 'd')]));
    }

    [Fact]
    public void A_hybrid_must_meet_all_obligations_and_cannot_expose_a_master_through_another_preview()
    {
        var mixed = new ArtifactProfile("watch", ["music", "gallery", "story"], [], ["opening", "ending"],
            [Clip, Cover, Start]);
        var files = new[] {
            Entry, File("film.webm", 'a'), File("song.mp3", 'c'), File("cover.jpg", 'd'), File("two.jpg", 'e'),
            File("previews/front/index.html", 'f'), File("previews/front/free.jpg", 'd'),
            File("previews/short/index.html", '1'), File("previews/short/clip.mp3", '2'),
            File("previews/short/clip.webm", '3'), File("previews/start/index.html", '4')
        };
        Assert.Null(Issue(mixed, files));
        foreach (var omitted in files)
            Assert.NotNull(Issue(mixed, files.Except([omitted]).ToArray()));
        foreach (var hash in new[] { 'a', 'c', 'e' })
            Assert.NotNull(Issue(mixed, [..files, File("previews/start/free.bin", hash)]));
        foreach (var seconds in new[] { 4, 31 })
            Assert.NotNull(Issue(mixed with {
                Previews = [Clip with { DurationSeconds = seconds }, Cover, Start]
            }, files));
    }

    private sealed class Storage : IWorkDeliveryConfig
    {
        public bool Enabled => true;
        public bool CanServeFiles => true;
        public string? Missing { get; set; }
        public bool HasFile(Guid releaseId, string path) => path != Missing;
        public bool IsEngineFile(string sha256) => false;
    }

    [Fact]
    public void The_original_manifest_byte_limit_is_not_reapplied_to_escaped_database_text()
    {
        var previews = Enumerable.Range(0, 20).Select(i => new ArtifactPreview($"round-{i}", "challenge",
            new string('星', 80), 10, new string('空', 200))).ToArray();
        var profile = new ArtifactProfile("play", ["game"], [], [], previews);
        var persisted = profile.ToJson();
        Assert.True(persisted.Length > WorkPackageInspector.MaxManifestBytes);
        var original = System.Text.Encoding.UTF8.GetBytes(persisted
            .Replace(@"\u661F", "星").Replace(@"\u7A7A", "空"));
        Assert.True(original.Length <= WorkPackageInspector.MaxManifestBytes);
        var files = previews.Select(p => File($"previews/{p.Slug}/index.html", 'c'))
            .Append(Entry).Append(File(WorkPackageManifest.FileName, 'a') with { Bytes = original.Length }).ToArray();
        using var stream = new MemoryStream(original);
        var parsed = WorkPackageManifest.Parse(stream, files.Select(f => f.Path).ToArray());
        var stored = WorkPackageManifest.ValidateStored(ArtifactProfile.Read(persisted)!, files);
        Assert.Equal(parsed.Samples.ToArray(), stored.Samples.ToArray());
    }

    [PostgresFact]
    public async Task Live_sales_recheck_the_exact_digest_of_every_approved_slot_and_its_dependencies()
    {
        await using var people = await TeamPeople.CreateAsync();
        await using var db = people.Db();
        var work = await PlayableWorks.SeedAsync(db, people.Accounts.Team("books", "owner"), WorkAudience.Public);
        var release = await db.WorkReleases.SingleAsync(r => r.WorkId == work);
        var profile = new ArtifactProfile("read", ["story"], [], ["opening", "end"], [Start with { Shared = ["page.css"] }]);
        var files = new[] { Entry, File("previews/start/index.html", 'd'), File("previews/start/light.js", 'e'),
            File(WorkPackageManifest.FileName, 'a'), File("page.css", '7') };
        var package = new ProcessedPackage("index.html", release.Sha256, files, files.Sum(f => f.Bytes));
        var sample = new PackageDeclarations(profile).Samples.Single();
        var declaration = ReleasePreviewRecord.From(release.Id, sample, 0, package);
        db.Set<ReleasePreviewRecord>().Add(declaration);
        release.ArtifactJson = profile.ToJson();
        foreach (var file in files.Skip(1))
            db.ReleaseFiles.Add(new ReleaseFileRecord { ReleaseId = release.Id, Path = file.Path,
                Sha256 = file.Sha256, Bytes = file.Bytes });
        var slot = new PreviewRecord { WorkId = work, Slug = sample.Slug, StateToken = Guid.NewGuid(),
            Slot = 1, CreatedAt = DateTimeOffset.UtcNow, Id = Guid.NewGuid() };
        var revision = new PreviewRevisionRecord { Id = Guid.NewGuid(), PreviewId = slot.Id, ReleaseId = release.Id,
            Title = sample.Title, Objective = sample.Objective, DurationSeconds = sample.DurationSeconds,
            Sha256 = declaration.Sha256, CreatedAt = DateTimeOffset.UtcNow };
        db.Previews.Add(slot);
        db.PreviewRevisions.Add(revision);
        await db.SaveChangesAsync();
        var storage = new Storage();
        using var passed = new MemoryCache(new MemoryCacheOptions());
        Task<string?> Check(bool live = true, bool list = false) =>
            ArtifactSalePolicy.IssueAsync(db, storage, work, release.Id, profile, live, default, list ? passed : null);
        Assert.Null(await Check(false));
        Assert.NotNull(await Check());
        slot.ActiveRevisionId = revision.Id;
        await db.SaveChangesAsync();
        Assert.Null(await Check());
        var manifest = db.ReleaseFiles.Where(f => f.ReleaseId == release.Id && f.Path == WorkPackageManifest.FileName);
        await manifest.ExecuteUpdateAsync(update => update.SetProperty(f => f.Bytes, 0L));
        Assert.NotNull(await Check(false));
        Assert.NotNull(await Check());
        await manifest.ExecuteDeleteAsync();
        Assert.NotNull(await Check(false));
        Assert.NotNull(await Check());
        var row = db.ReleaseFiles.Local.Single(f => f.ReleaseId == release.Id && f.Path == WorkPackageManifest.FileName);
        db.Entry(row).State = EntityState.Added;
        await db.SaveChangesAsync();
        Assert.Null(await Check());
        storage.Missing = files[2].Path;
        Assert.NotNull(await Check());
        storage.Missing = null;
        await db.ReleaseFiles.Where(f => f.ReleaseId == release.Id && f.Path == files[2].Path)
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.Sha256, new string('f', 64)));
        Assert.NotNull(await Check(false));
        Assert.NotNull(await Check());

        // A list reads the files of a version until they pass, then only what can change.
        Assert.NotNull(await Check(list: true));
        await db.ReleaseFiles.Where(f => f.ReleaseId == release.Id && f.Path == files[2].Path)
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.Sha256, files[2].Sha256));
        Assert.Null(await Check(list: true));
        await db.ReleaseFiles.Where(f => f.ReleaseId == release.Id).ExecuteDeleteAsync();
        Assert.Null(await Check(list: true));
        storage.Missing = files[2].Path;
        Assert.NotNull(await Check(list: true));
        storage.Missing = null;
        await db.Previews.Where(s => s.Id == slot.Id).ExecuteUpdateAsync(set => set.SetProperty(s => s.ActiveRevisionId, (Guid?)null));
        Assert.NotNull(await Check(list: true));
        await db.Previews.Where(s => s.Id == slot.Id).ExecuteUpdateAsync(set => set.SetProperty(s => s.ActiveRevisionId, revision.Id));
        Assert.Null(await Check(list: true));
        await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        Assert.NotNull(await Check(list: true));
    }
}
