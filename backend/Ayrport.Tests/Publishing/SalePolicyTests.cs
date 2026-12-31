using Ayrport.Application.Delivery;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Ayrport.Tests.Publishing;

public sealed class SalePolicyTests
{
    private const char Engine = '9';

    /// <summary>Files with the same letter have the same content.</summary>
    private static ReleaseFile File(string path, char content, bool open = false) =>
        new(path, 10, new string(content, 64), Path.GetExtension(path) switch
        {
            ".html" => "text/html", ".js" => "text/javascript", ".css" => "text/css",
            ".woff2" => "font/woff2", ".wasm" => "application/wasm",
            ".png" => "image/png", ".mp3" => "audio/mpeg", ".webm" => "video/webm", _ => "application/octet-stream"
        }, open);

    /// <summary>What every version here has: its page, its cover, and the page of its preview.</summary>
    private static readonly ReleaseFile[] Pages = [File("index.html", 'a'), File("cover.png", 'b'), File("free/index.html", 'c')];

    private static WorkPreview Preview(string mode, params string[] files) =>
        new("free", mode, "Free", 10, "free/index.html?start", Files: ["free/index.html", .. files]);

    private static readonly WorkPreview Challenge = Preview(WorkPreview.Challenge);

    private static WorkContents Work(string action, string category, params WorkPreview[] previews) =>
        TestVersions.Says() with { Action = action, Categories = [category], Previews = previews };

    private static string? Issue(WorkContents work, params ReleaseFile[] files) =>
        SalePolicy.OfferingIssue(work, [.. Pages, .. files], [new string(Engine, 64)]);

    [Fact]
    public void A_game_or_a_poem_can_be_sold_without_a_preview()
    {
        Assert.Null(Issue(Work("play", "game")));
        Assert.Null(Issue(Work("read", "poem")));
        Assert.Null(Issue(Work("play", "game", Challenge)));
    }

    [Fact]
    public void Every_preview_says_which_files_it_loads()
    {
        var silent = Challenge with { Id = "silent", Files = null };
        Assert.Contains("“files” of every preview", Issue(Work("play", "game", Challenge, silent)));
    }

    [Fact]
    public void Previews_have_a_folder_that_neither_the_work_nor_a_chapter_starts_in()
    {
        const string message = "a folder of its own";
        Assert.Contains(message, Issue(Work("play", "game", Challenge with { Entry = "free.html", Files = ["free.html"] }),
            File("free.html", 'd')));
        Assert.Contains(message, Issue(Work("play", "game", Challenge) with { Entry = "free/all.html" }, File("free/all.html", 'd')));
        Assert.Contains(message, Issue(Work("play", "game", Challenge) with { Chapters = [new("two", "Two", "free/two.html#start")] },
            File("free/two.html", 'd')));
    }

    [Theory]
    [InlineData("game.js", 'd', false, false)]
    [InlineData("levels/one.bin", 'd', false, false)]
    [InlineData("engine.wasm", 'd', false, false)]
    [InlineData("index.html", 'a', false, false)]
    [InlineData("engine.js", 'd', true, true)]
    [InlineData("engine.wasm", Engine, false, true)]
    [InlineData("theme.css", 'd', false, true)]
    [InlineData("text.woff2", 'd', false, true)]
    [InlineData("cover.png", 'b', false, true)]
    public void Outside_its_folder_a_preview_loads_only_what_is_no_part_of_the_sold_work(string path, char content, bool open, bool allowed)
    {
        var files = Pages.Any(file => file.Path == path) ? [] : new[] { File(path, content, open) };
        var issue = Issue(Work("play", "game", Preview(WorkPreview.Challenge, path)), files);
        if (allowed) Assert.Null(issue);
        else Assert.Contains($"A preview loads “{path}”", issue);
        // The same goes for a copy of it in the preview's folder, whatever that is called.
        issue = Issue(Work("play", "game", Preview(WorkPreview.Challenge, "free/copy.css")), [.. files, File("free/copy.css", content)]);
        if (allowed) Assert.Null(issue);
        else Assert.Contains($"A preview has all of “{path}”", issue);
    }

    [Fact]
    public void Previews_can_share_files_among_themselves()
    {
        var other = Challenge with { Id = "other", Entry = "other/index.html", Files = ["other/index.html", "free/stage.js"] };
        Assert.Null(Issue(Work("play", "game", Preview(WorkPreview.Challenge, "free/stage.js"), other),
            File("other/index.html", 'd'), File("free/stage.js", 'e')));
    }

    [Fact]
    public void A_story_has_an_excerpt_and_keeps_a_chapter_for_its_buyers()
    {
        var start = Preview(WorkPreview.Excerpt) with { ContinueAt = "one" };
        WorkContents Story(params WorkPreview[] previews) => Work("read", "story", previews) with
        {
            Chapters = [new("one", "One", "index.html#one"), new("two", "Two", "index.html#two")]
        };
        Assert.Null(Issue(Story(start)));
        Assert.Contains("with which chapter the story goes on", Issue(Story()));
        Assert.Contains("with which chapter the story goes on", Issue(Story(start with { ContinueAt = null })));
        Assert.Contains("with which chapter the story goes on", Issue(Story(Challenge)));
        // Reading makes it a story, unless it is a poem.
        Assert.NotNull(Issue(Story() with { Categories = ["essay"] }));
        Assert.Null(Issue(Story() with { Categories = ["poem"] }));

        var rest = start with { Id = "rest", Entry = "free/rest.html", Files = ["free/rest.html"], ContinueAt = "two" };
        Assert.Contains("Keep at least one chapter", Issue(Story(start, rest), File("free/rest.html", 'd')));
        Assert.Contains("“text.js”", Issue(Story(Preview(WorkPreview.Excerpt, "free/part.js") with { ContinueAt = "one" }),
            File("text.js", 'd'), File("free/part.js", 'd')));
    }

    [Theory]
    [InlineData("listen", "music", "mp3")]
    [InlineData("watch", "video", "webm")]
    public void A_recording_has_a_short_cut_of_its_own(string action, string category, string type)
    {
        var (whole, part) = (File($"whole.{type}", 'd'), File($"free/part.{type}", 'e'));
        var cut = Preview(WorkPreview.Excerpt, part.Path);
        Assert.Null(Issue(Work(action, category, cut), whole, part));
        foreach (var seconds in new[] { 5, 30 })
            Assert.Null(Issue(Work(action, category, cut with { Seconds = seconds }), whole, part));
        const string message = "an excerpt of 5 to 30 seconds";
        foreach (var seconds in new[] { 4, 31 })
            Assert.Contains(message, Issue(Work(action, category, cut with { Seconds = seconds }), whole, part));
        Assert.Contains(message, Issue(Work(action, category), whole));
        Assert.Contains(message, Issue(Work(action, category, cut with { Mode = WorkPreview.Challenge }), whole, part));
        Assert.Contains(message, Issue(Work(action, category, Preview(WorkPreview.Excerpt)), whole, part));
        Assert.Contains(message, Issue(Work(action, category, cut), part));
        Assert.Contains($"all of “{whole.Path}”", Issue(Work(action, category, cut), whole, part with { Sha256 = whole.Sha256 }));
        Assert.Contains($"loads “{whole.Path}”", Issue(
            Work(action, category, Preview(WorkPreview.Excerpt, part.Path, whole.Path)), whole, part));
    }

    [Fact]
    public void One_of_several_pictures_can_be_seen_whole()
    {
        ReleaseFile[] pictures = [File("one.png", 'd'), File("two.png", 'e'), File("three.png", 'f')];
        var shown = Preview(WorkPreview.Excerpt, "free/one.png");
        Assert.Null(Issue(Work("view", "image", shown), [.. pictures, File("free/one.png", 'd')]));
        Assert.Null(Issue(Work("view", "image", shown), [.. pictures, File("free/one.png", '1')]));

        const string message = "Show one of the pictures in an excerpt";
        Assert.Contains(message, Issue(Work("view", "image"), pictures));
        Assert.Contains(message, Issue(Work("view", "image", Preview(WorkPreview.Excerpt)), pictures));
        Assert.Contains(message, Issue(Work("view", "image", shown), pictures[0], File("free/one.png", 'd')));
        // Everybody sees the cover already, so it isn't what is left for buyers.
        Assert.Contains(message, Issue(Work("view", "image", shown), File("free/one.png", 'd')));
        Assert.Contains("A preview has all of", Issue(Work("view", "image", Preview(WorkPreview.Excerpt, "free/one.png", "free/two.png")),
            [.. pictures, File("free/one.png", 'd'), File("free/two.png", 'e')]));
    }

    [Fact]
    public void A_work_of_several_kinds_needs_what_each_of_them_needs()
    {
        var mixed = Work("watch", "music",
            Preview(WorkPreview.Excerpt, "free/part.mp3", "free/part.webm", "free/one.png") with { ContinueAt = "one" }) with
        {
            Categories = ["music", "gallery", "story"],
            Chapters = [new("one", "One", "index.html#one"), new("two", "Two", "index.html#two")]
        };
        ReleaseFile[] files =
        [
            File("film.webm", '1'), File("song.mp3", '2'), File("one.png", '3'), File("two.png", '4'),
            File("free/part.mp3", '5'), File("free/part.webm", '6'), File("free/one.png", '3')
        ];
        Assert.Null(Issue(mixed, files));
        foreach (var missing in files.Where(file => file.Path != "one.png"))
            Assert.NotNull(Issue(mixed, [.. files.Except([missing])]));
        Assert.NotNull(Issue(mixed with { Chapters = [new("one", "One", "index.html#one")] }, files));
    }

    private sealed class Storage : IWorkDeliveryConfig
    {
        public bool Enabled { get; set; } = true;
        public bool CanServeFiles => true;
        public string? Missing { get; set; }
        public bool HasFile(Guid releaseId, string path) => path != Missing;
        public IReadOnlyCollection<string> EngineFiles => [];
    }

    [PostgresFact]
    public async Task A_sale_needs_the_live_version_with_all_its_files_and_a_list_reads_what_it_says_only_once()
    {
        await using var people = await TeamPeople.CreateAsync();
        await using var db = people.Db();
        var work = await PlayableWorks.SeedAsync(db, people.Accounts.Team("books", "owner"), WorkAudience.Public,
            change: says => says with { Previews = [Challenge] });
        var release = await db.WorkReleases.SingleAsync(r => r.WorkId == work);
        db.ReleaseFiles.Add(TestVersions.File(release.Id, "free/index.html", sha256: new string('c', 64)));
        await db.SaveChangesAsync();
        var storage = new Storage();
        using var passed = new MemoryCache(new MemoryCacheOptions());
        async Task<string?> Check(bool live = true, bool list = false, bool opening = false) => (await SalePolicy.IssuesAsync(db, storage,
            [(work, release.Id)], live, default, list ? passed : null, opening))[release.Id];
        var title = db.Works.Where(w => w.Id == work);

        Assert.Null(await Check());
        storage.Missing = "free/index.html";
        Assert.NotNull(await Check(live: false));
        storage.Missing = null;
        storage.Enabled = false;
        Assert.NotNull(await Check(live: false));
        storage.Enabled = true;

        // A version that isn't out yet is checked before its review.
        await title.ExecuteUpdateAsync(set => set.SetProperty(w => w.IsPublished, false));
        Assert.NotNull(await Check());
        Assert.Null(await Check(live: false));
        await title.ExecuteUpdateAsync(set => set.SetProperty(w => w.IsPublished, true)
            .SetProperty(w => w.Audience, WorkAudience.Unlisted));
        Assert.NotNull(await Check());
        Assert.Null(await Check(opening: true));
        await title.ExecuteUpdateAsync(set => set.SetProperty(w => w.Audience, WorkAudience.Public));

        // What a version has never changes, so a list keeps for a while that it passed. The rest it asks each time.
        var copy = db.ReleaseFiles.Where(f => f.ReleaseId == release.Id && f.Path == "free/index.html");
        await copy.ExecuteUpdateAsync(set => set.SetProperty(f => f.Sha256, new string('b', 64)));
        Assert.Contains("A preview has all of", await Check(list: true));
        await copy.ExecuteUpdateAsync(set => set.SetProperty(f => f.Sha256, new string('c', 64)));
        Assert.Null(await Check(list: true));
        await db.ReleaseFiles.Where(f => f.ReleaseId == release.Id).ExecuteDeleteAsync();
        Assert.Null(await Check(list: true));
        storage.Missing = "free/index.html";
        Assert.NotNull(await Check(list: true));
        storage.Missing = null;
        await title.ExecuteUpdateAsync(set => set.SetProperty(w => w.HiddenAt, DateTimeOffset.UtcNow));
        Assert.NotNull(await Check(list: true));
        Assert.NotNull(await Check(live: false));
    }
}
