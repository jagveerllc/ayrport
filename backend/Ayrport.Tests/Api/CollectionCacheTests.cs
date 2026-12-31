using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Accounts;
using MediatR;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

/// <summary>What visitors share of the list of collections, and with whom nobody shares.</summary>
public sealed class CollectionCacheTests
{
    private const string List = "/api/collections";

    /// <summary>Keeps answers for good, for all hosts of a test: what one was told would reach every other.</summary>
    private sealed class Kept : IOutputCacheStore
    {
        public ConcurrentDictionary<string, (byte[] Value, TimeSpan For)> Answers { get; } = [];

        public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken) =>
            ValueTask.FromResult<byte[]?>(Answers.GetValueOrDefault(key).Value);

        public ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
        {
            Answers[key] = (value, validFor);
            return ValueTask.CompletedTask;
        }
    }

    private static Task<TeamPeople> StartAsync(IOutputCacheStore? answers = null, Action<IServiceCollection>? services = null) => TeamPeople.CreateAsync((connection, subject, claims) =>
        new AyrportApiFactory(new()
        {
            ["ConnectionStrings:Database"] = connection, ["Catalog:EnabledKinds:0"] = "poem", ["Catalog:EnabledKinds:1"] = "game"
        }, configure: builder => builder.UseTestSubject(subject, claims).ConfigureTestServices(services ?? (_ => { }))) { Answers = answers ?? new NothingKept() });

    private static async Task<Guid> SaveAsync(HttpClient owner, string title, params Guid[] works)
    {
        var id = Guid.NewGuid();
        using var saved = await owner.PutAsJsonAsync($"{List}/{id}",
            new { title, visibility = "public", color = "#1b3a8c", revision = 0, items = works.Select(work => new { id = work }) });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        return id;
    }

    private static async Task<Guid[]> IdsAsync(HttpClient client, string query = "") =>
        [.. (await client.GetFromJsonAsync<JsonElement>(List + query)).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid())];

    [PostgresFact]
    public async Task Only_visitors_share_an_answer_and_only_for_the_same_question()
    {
        var kept = new Kept();
        await using var people = await StartAsync(kept);
        var host = people.Host("ada");
        using var ada = host.CreateClient();
        using var bea = people.As("bea");
        using var guest = people.Anonymous();
        using var another = people.Anonymous();
        people.Accounts.Publish(people.Accounts.Personal("ada"));
        using var key = host.ClientFor(await TestKeys.MakeAsync(ada, people.Accounts.Personal("ada")));

        await using var db = people.Db();
        var work = await PlayableGames.SeedAsync(db, people.Accounts.Personal("ada"), GameAudience.Public);
        var first = await SaveAsync(ada, "First", work);
        foreach (var reader in new[] { ada, bea, key })
            Assert.Equal([first], await IdsAsync(reader));
        Assert.Empty(kept.Answers);

        var second = await SaveAsync(ada, "Second", work);
        Assert.Equal([second, first], await IdsAsync(guest));
        var third = await SaveAsync(ada, "Third", work);
        await db.RelateAsync(people.Accounts.Personal("ada"), RelationKinds.Block, people.Accounts.Personal("bea"));
        // What a visitor was told isn't for someone whom the owner blocked, or for anyone else who signed in.
        Assert.Empty(await IdsAsync(bea));
        Assert.Equal([third, second, first], await IdsAsync(ada));
        Assert.Equal([third, second, first], await IdsAsync(key));
        using (var shared = await another.GetAsync(List))
        {
            Assert.Equal("no-store", shared.Headers.CacheControl?.ToString());
            Assert.False(JsonDocument.Parse(await shared.Content.ReadAsStreamAsync()).RootElement.GetProperty("items")[0].GetProperty("mine").GetBoolean());
        }
        Assert.Equal([second, first], await IdsAsync(another));

        // Another question has an answer of its own.
        Assert.Equal([third, second, first], await IdsAsync(guest, "?sort=new"));
        Assert.Equal(2, kept.Answers.Count);
        // One that is listed for a moment longer opens for nobody.
        (await ada.DeleteAsync($"{List}/{second}")).EnsureSuccessStatusCode();
        Assert.Contains(second, await IdsAsync(guest));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"{List}/{second}")).StatusCode);
    }

    /// <summary>An answer is kept under the text of its question, so a stranger mustn't be able to think up many of them.</summary>
    [PostgresFact]
    public async Task A_question_that_the_app_does_not_ask_is_not_kept()
    {
        var kept = new Kept();
        await using var people = await StartAsync(kept);
        using var guest = people.Anonymous();
        foreach (var question in new[]
                 {
                     "q=d", "maker=" + people.Accounts.Personal("ada"), "mine=true", "mine=false", "utm=1", "kind=poem&q=d", "kind=poem&kind=", "kind=",
                     "kind=Poem", "color=blue&color=", "color=beige", "color=BLUE", "sort=new&sort=new", "sort=new%20", "sort="
                 })
            await guest.GetAsync($"{List}?{question}");
        Assert.Empty(kept.Answers);

        foreach (var host in new[] { "one.example.org", "two.example.org:81" })
            foreach (var address in new[] { List + "?color=blue", "/sitemap.xml", "/sitemap.xml?x=" + host })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                request.Headers.Host = host;
                (await guest.SendAsync(request)).EnsureSuccessStatusCode();
            }
        // One for the list and one for the sitemap, whatever else a request says.
        Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(10)], kept.Answers.Values.Select(answer => answer.For).Order());
    }

    [PostgresFact]
    public async Task Visitors_shuffle_among_a_few_orders()
    {
        var kept = new Kept();
        await using var people = await StartAsync(kept);
        using var guest = people.Anonymous();
        await using var db = people.Db();
        await db.KnowAsync(people.Accounts.Personal("ada"), "ada", people.Accounts.Handle("ada"));
        var work = await PlayableGames.SeedAsync(db, people.Accounts.Personal("ada"), GameAudience.Public);
        for (var i = 0; i < 30; i++)
            db.Set<ExhibitionRecord>().Add(new ExhibitionRecord
            {
                Id = Guid.NewGuid(), Owner = "ada", Title = $"Shelf {i}", Visibility = CollectionVisibility.Public, Revision = 1,
                WorkIds = [work], UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-i)
            });
        await db.SaveChangesAsync();

        var orders = new HashSet<string>();
        for (var i = 0; i < 100; i++)
            orders.Add(string.Join(',', await IdsAsync(guest, "?sort=shuffle")));

        Assert.InRange(orders.Count, 5, 16);
        Assert.Equal(orders.Count, kept.Answers.Count);
    }

    [PostgresFact]
    public async Task Who_asked_first_can_leave_without_the_others_going_without()
    {
        var gate = new Gate();
        await using var people = await StartAsync(new Kept(), services => services.AddSingleton<IPipelineBehavior<ListCollectionsQuery, CollectionList?>>(gate));
        using var ada = people.As("ada");
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("works", "ada");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var work = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var id = await SaveAsync(ada, "First", work);
        using var gone = new CancellationTokenSource();

        var first = guest.GetAsync(List, gone.Token);
        await gate.Reached.Task;
        var others = Enumerable.Range(0, 5).Select(_ => IdsAsync(guest)).ToArray();
        await gone.CancelAsync();
        gate.Open.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        foreach (var answer in await Task.WhenAll(others))
            Assert.Equal([id], answer);
    }

    /// <summary>Holds the list back until it opens, or until the request is given up.</summary>
    private sealed class Gate : IPipelineBehavior<ListCollectionsQuery, CollectionList?>
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Open { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<CollectionList?> Handle(ListCollectionsQuery request, RequestHandlerDelegate<CollectionList?> next, CancellationToken ct)
        {
            Reached.TrySetResult();
            await Open.Task;
            ct.ThrowIfCancellationRequested();
            return await next(ct);
        }
    }

    [PostgresFact]
    public async Task A_page_asks_once_what_its_publishers_may_do()
    {
        await using var people = await StartAsync();
        using var ada = people.As("ada");
        using var guest = people.Anonymous();
        await using var db = people.Db();
        var works = new List<Guid>();
        foreach (var name in new[] { "one", "two", "three" })
        {
            var workspace = people.Accounts.Team(name, "ada");
            people.Accounts.Publish(workspace);
            works.Add(await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: name));
        }
        foreach (var title in new[] { "First", "Second" })
            await SaveAsync(ada, title, [.. works]);

        var before = people.Accounts.PublishingQuestions;
        Assert.Equal(2, (await IdsAsync(guest)).Length);
        Assert.Equal(works.Count, people.Accounts.PublishingQuestions - before);
    }
}
