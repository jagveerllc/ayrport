using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Ayrport.Tests.Api;

public sealed partial class CreatorMarketPostgresTests
{
    private IDeliveryMeter? meter;
    private readonly ReadCounter reads = new();

    private sealed class VisitorMeter : IDeliveryMeter
    {
        internal bool Available { get; set; }

        public Task<DownloadRoom> CountAsync(string workspaceId, int? limitMb, string? subject, long bytes,
            CancellationToken ct = default) => Task.FromResult(DownloadRoom.Counted);

        public Task<bool> MayStartAsync(string workspaceId, int? limitMb, string? subject,
            CancellationToken ct = default) => Task.FromResult(subject != "buyer" || Available);
    }

    private Task SeedEntryPointAsync(AyrportDbContext db, Guid release) => StoreAsync(db, release, "index.html", "A page");

    /// <summary>A file of the version, in the database and in storage.</summary>
    private async Task StoreAsync(AyrportDbContext db, Guid release, string path, string content, string type = "text/html")
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        await db.ReleaseFiles.Where(f => f.ReleaseId == release && f.Path == path).ExecuteDeleteAsync();
        db.ChangeTracker.Entries<ReleaseFileRecord>().Where(f => f.Entity.ReleaseId == release && f.Entity.Path == path).ToList()
            .ForEach(f => f.State = EntityState.Detached);
        db.ReleaseFiles.Add(TestVersions.File(release, path, type, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes))));
        await db.SaveChangesAsync();
        var target = Path.Combine(root, "releases", release.ToString("N"), path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllBytesAsync(target, bytes);
    }

    [PostgresFact]
    public async Task An_exhausted_visitor_or_missing_release_cannot_receive_a_checkout_opportunity()
    {
        var visitor = new VisitorMeter();
        meter = visitor;
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, true, "Sail");
        var release = db.Works.Local.Single().ActiveReleaseId!.Value;
        await SeedEntryPointAsync(db, release);
        using var owner = people.As("owner");
        using var buyer = people.As("buyer");
        reviewed = true;
        var work = $"/api/works/{id}";
        await Read(await PriceAsync(owner, workspace, id));

        async Task<string?> Link() =>
            (await Read(await buyer.GetAsync(work))).GetProperty("purchase").GetProperty("url").GetString();

        // A list asks for the price that everyone sees, in nobody's name. Only an offer to this person is a checkout opportunity.
        bool Quoted() => calls.Any(call => call.Path == "/v1/commerce/quote" && call.Body.GetProperty("accountSub").GetString() == "buyer");

        Assert.Equal("", await Link());
        await TeamPeople.AssertProblemAsync(await buyer.PostAsync(work + "/launch", null),
            HttpStatusCode.TooManyRequests, "visitor-download-limit");
        var catalog = await Read(await buyer.GetAsync("/api/works"));
        Assert.Equal("", Assert.Single(catalog.GetProperty("items").EnumerateArray())
            .GetProperty("purchase").GetProperty("url").GetString());
        Assert.False(Quoted());

        visitor.Available = true;
        File.Delete(Path.Combine(root, "releases", release.ToString("N"), "index.html"));
        Assert.Equal("", await Link());
        Assert.False(Quoted());
        await SeedEntryPointAsync(db, release);
        Assert.Contains("offer=listing-", await Link());

        // A returning buyer keeps their license. Normal delivery limits still apply.
        bought.Add(TitleBinding.Resource(id));
        visitor.Available = false;
        await TeamPeople.AssertProblemAsync(await buyer.PostAsync(work + "/launch", null),
            HttpStatusCode.TooManyRequests, "visitor-download-limit");
        visitor.Available = true;
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync(work + "/launch", null)).StatusCode);
    }

    [PostgresFact]
    public async Task Only_a_titles_own_page_asks_for_an_offer_and_lists_share_one_price()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, true, "Sail");
        var release = db.Works.Local.Single().ActiveReleaseId!.Value;
        await SeedEntryPointAsync(db, release);
        using var owner = people.As("owner");
        using var buyer = people.As("buyer");
        reviewed = true;
        var work = $"/api/works/{id}";
        await Read(await PriceAsync(owner, workspace, id));
        int Quotes() => calls.Count(call => call.Path == "/v1/commerce/quote");

        for (var visit = 0; visit < 2; visit++)
        {
            var card = Assert.Single((await Read(await buyer.GetAsync("/api/works"))).GetProperty("items").EnumerateArray());
            Assert.Equal("", card.GetProperty("purchase").GetProperty("url").GetString());
            Assert.Equal(300, card.GetProperty("purchase").GetProperty("offers")[0].GetProperty("amount").GetInt64());
        }
        Assert.Equal(JsonValueKind.Null, Assert.Single(calls, call => call.Path == "/v1/commerce/quote").Body.GetProperty("accountSub").ValueKind);

        Assert.Equal(HttpStatusCode.NotFound, (await buyer.GetAsync(work + "/scores")).StatusCode);
        Assert.Equal(1, Quotes());
        Assert.Contains("offer=listing-", (await Read(await buyer.GetAsync(work))).GetProperty("purchase").GetProperty("url").GetString());
        Assert.Equal(2, Quotes());

        bought.Add(TitleBinding.Resource(id));
        Assert.Equal(HttpStatusCode.OK, (await buyer.GetAsync(work + "/scores")).StatusCode);
        Assert.Equal(JsonValueKind.Null, Assert.Single((await Read(await buyer.GetAsync("/api/works"))).GetProperty("items").EnumerateArray())
            .GetProperty("purchase").ValueKind);
        Assert.Equal(2, Quotes());
    }
    /// <summary>Counts what the API reads from the database.</summary>
    private sealed class ReadCounter : DbCommandInterceptor
    {
        private int reads;

        internal int Take() => Interlocked.Exchange(ref reads, 0);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref reads);
            return ValueTask.FromResult(result);
        }
    }

    [PostgresFact]
    public async Task A_list_reads_no_more_from_the_database_for_many_titles_on_sale_than_for_one()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();

        async Task SellAsync()
        {
            var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
            var work = db.Works.Local.Single(w => w.Id == id);
            await SeedEntryPointAsync(db, work.ActiveReleaseId!.Value);
            (work.CreatorProduct, work.CreatorSale, work.CreatorPrice) = ("ayrport", true, 300);
            await db.SaveChangesAsync();
        }

        // The first list of a host looks at what is in the versions, and later ones only at what can change.
        async Task<(int First, int Later)> ReadsAsync(int titles)
        {
            using var guest = people.Anonymous();
            var counts = new List<int>();
            for (var visit = 0; visit < 2; visit++)
            {
                reads.Take();
                var list = (await Read(await guest.GetAsync("/api/works"))).GetProperty("items").EnumerateArray().ToList();
                counts.Add(reads.Take());
                Assert.Equal(titles, list.Count(card => card.GetProperty("purchase").GetProperty("offers").GetArrayLength() == 1));
            }
            return (counts[0], counts[1]);
        }

        await SellAsync();
        var one = await ReadsAsync(1);
        for (var more = 0; more < 4; more++) await SellAsync();
        Assert.Equal(one, await ReadsAsync(5));
        Assert.True(one.Later < one.First);
    }
}
