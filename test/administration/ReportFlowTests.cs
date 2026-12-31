using System.Net;
using System.Net.Http.Json;
using Administration.Domain;
using Administration.Infrastructure;
using Administration.Tests;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Ayrport.AdministrationInterop;

public sealed class ReportFlowTests
{
    private sealed class Lookup : HttpMessageHandler
    {
        public HttpMessageInvoker? Product { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Product!.SendAsync(request, ct);
    }

    [Fact]
    public async Task A_title_report_crosses_the_bridge_and_the_decision_reaches_players()
    {
        const string queue = "ayrport";
        using var membership = new StubAccounts(request =>
        {
            Assert.EndsWith("/independent", request.RequestUri!.AbsolutePath);
            return StubAccounts.Json("""{"independent":true}""");
        });
        using var lookup = new Lookup();
        await using var desk = new ConsoleFactory
        {
            UseCases = true, Queue = queue, ItemKind = "title", Membership = membership, Items = lookup
        };
        using var reviewer = desk.Connect("reviewer");
        using var deputy = desk.Connect("deputy");
        using var ownership = new StubAccounts(request =>
        {
            Assert.EndsWith("/owns", request.RequestUri!.AbsolutePath);
            return StubAccounts.Json("""{"owner":true}""");
        });
        await using var site = new ConsoleFactory
        {
            UseCases = true, Public = true, Queue = queue, Beside = desk, Membership = ownership,
            Settings =
            {
                ["Support:Ownership:Origin"] = "https://accounts.example.test",
                ["Support:Ownership:InstanceId"] = "directory",
                ["Support:Ownership:OwnerKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            }
        };
        using var owner = site.Connect("editor", "support-api", "support");
        using var accounts = new StubAccounts(request =>
        {
            Assert.EndsWith("/workspaces/independence", request.RequestUri!.AbsolutePath);
            return StubAccounts.Json("""{"independent":true}""");
        });
        await using var people = await TeamPeople.CreateAsync((connection, subject, claims) => new AyrportApiFactory(
            new()
            {
                ["AdministrationSupport:Enabled"] = "true",
                ["AdministrationSupport:Origin"] = "https://support.invalid",
                ["AdministrationSupport:ItemKinds:0"] = "title",
                ["AdministrationSupport:ServiceKey"] = desk.MachineKey,
                ["ConnectionStrings:Database"] = connection
            },
            configure: builder =>
            {
                builder.UseTestSubject(subject, claims);
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton(accounts.Transport);
                    services.AddHttpClient("administration-support").ConfigurePrimaryHttpMessageHandler(desk.Server.CreateHandler);
                    // Start a separate replica with the Support poller only after observing the pending decision.
                    if (subject != "poller") return;
                    services.AddAccountsWorker<AyrportDbContext>();
                    foreach (var service in services.Where(s => s.ServiceType == typeof(IHostedService)
                        && s.ImplementationType?.Name.StartsWith("AccountsWorker", StringComparison.Ordinal) == true).ToList())
                        services.Remove(service);
                });
            }));
        await using var db = people.Db();
        var workspace = people.Accounts.Team("works", "editor");
        people.Accounts.Publish(workspace);
        var title = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Reported title");
        var second = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Unrelated title");
        using var server = new HttpMessageInvoker(people.Host(null!).Server.CreateHandler());
        lookup.Product = server;
        using var player = people.As("reader-" + title, "reader@example.test");
        var path = $"/api/works/{title}";
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync(path)).StatusCode);
        player.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        for (var i = 0; i < 2; i++)
        {
            var report = await player.PostAsJsonAsync("/api/reports", new { kind = "title", id = title, category = "spam" });
            Assert.True(report.StatusCode == HttpStatusCode.NoContent, report.StatusCode + " " + await report.Content.ReadAsStringAsync());
        }
        player.DefaultRequestHeaders.Remove("Idempotency-Key");
        await using var cases = desk.Database();
        var ticket = await cases.Cases.SingleAsync(c => c.Instance == queue && c.ItemId == title.ToString());
        Assert.Equal(title.ToString(), ticket.ItemId);
        Assert.Equal("reader-" + title, ticket.Applicant);
        var result = await reviewer.PostAsJsonAsync($"/api/cases/{ticket.Id}/actions",
            new CaseAction(Guid.NewGuid(), ticket.Revision, "restrict", "Confirmed violation"));
        result.EnsureSuccessStatusCode();
        Assert.True((await result.Content.ReadFromJsonAsync<CaseView>())!.ItemDecision is { Hidden: true, Status: "waiting" });
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync(path)).StatusCode);

        // A guest reference remains inert until a specialist links it to the same title through the product.
        await using var intake = desk.Services.CreateAsyncScope();
        var guest = await intake.ServiceProvider.GetRequiredService<CaseDesk>().Open(
            new Intake(queue, "copyright", "public reference", "Synthetic notice", null, false,
                Guid.NewGuid(), new string('b', 64)), null, default);
        var actions = $"/api/cases/{guest.Id}/actions";
        var link = new CaseAction(Guid.NewGuid(), 1, "link-item", "Matched to the public title")
            { ItemKind = "title", ItemId = title.ToString() };
        (await reviewer.PostAsJsonAsync(actions, link)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync(path)).StatusCode);
        (await reviewer.PostAsJsonAsync(actions, new CaseAction(Guid.NewGuid(), 2, "restrict", "Reviewed notice")))
            .EnsureSuccessStatusCode();

        async Task CheckServing(bool hidden)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!await cases.Heads.AsNoTracking().AnyAsync(h => h.Instance == queue && h.Acknowledged == h.Position, limit.Token))
                await Task.Delay(150, limit.Token);
            var view = await reviewer.GetFromJsonAsync<CaseView>($"/api/cases/{ticket.Id}");
            Assert.Equal("acknowledged", view!.ItemDecision!.Status);
            Assert.Equal(hidden, view.ItemDecision.Hidden);
            Assert.Equal(hidden ? HttpStatusCode.NotFound : HttpStatusCode.OK, (await player.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await player.GetAsync($"/api/works/{second}")).StatusCode);
        }
        async Task Overturn(Guid id, int revision)
        {
            (await owner.PostAsJsonAsync($"/api/support/cases/{id}/messages",
                new CaseAction(Guid.NewGuid(), revision, "appeal", "Please reconsider"))).EnsureSuccessStatusCode();
            (await deputy.PostAsJsonAsync($"/api/cases/{id}/actions",
                new CaseAction(Guid.NewGuid(), revision + 1, "overturn", "Ground withdrawn"))).EnsureSuccessStatusCode();
        }
        using var poller = people.As("poller");
        await CheckServing(true);
        await Overturn(ticket.Id, ticket.Revision + 1);
        await CheckServing(true);
        await Overturn(guest.Id, 3);
        await CheckServing(false);
    }
}
