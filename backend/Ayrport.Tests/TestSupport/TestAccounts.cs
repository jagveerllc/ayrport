using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Access;
using Ayrport.Application.Retention;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Contracts.Problems;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.TestSupport;

/// <summary>
/// Accounts for the tests: workspaces, who is in them and what they may publish, kept in memory. Every person has a
/// Personal workspace from the first question about them, without a publishing right. One instance can stand behind
/// several hosts, as Accounts does behind Ayrport's replicas. The client that asks the real service over HTTP has its
/// own tests (<c>AccountsWorkspaceAccessTests</c>).
/// </summary>
public sealed class TestAccounts : IWorkspaceDirectory, IWorkspaceEntitlements, IWorkspaceMemberships, IWorkspaceStandings
{
    /// <summary>A paid-through time no test reaches.</summary>
    public static readonly DateTimeOffset LongPaid = new(2099, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>What every host needs to know about Accounts. Nothing answers at these addresses.</summary>
    public static readonly IReadOnlyDictionary<string, string?> Settings = new Dictionary<string, string?>
    {
        ["App:PublicUrl"] = "http://app.ayrport.localhost:4200",
        ["Accounts:Url"] = "https://account.example.test", ["Accounts:ApiUrl"] = "https://accounts-api.example.test",
        ["Accounts:Issuer"] = "https://idp.example.test/realms/example", ["Accounts:ClientSecret"] = "test-only"
    };

    private sealed record Workspace(string Id, string Slug, string Name, string Kind, Dictionary<string, WorkspaceRole> Members)
    {
        public PublishingEntitlement? Publishing { get; set; }
        public bool Deleted { get; set; }
    }

    /// <summary>What was handed to it to email: the path, such as <c>/v1/emails/invitations</c>, and the body.</summary>
    public ConcurrentQueue<(string Path, JsonElement Body)> Emails { get; } = [];

    /// <summary>What it says about an email: <c>queued</c>, or <c>skipped</c> when the person gets none. Null answers nothing.</summary>
    public string? EmailStatus { get; set; } = "queued";

    /// <summary>What its marketplace sells now.</summary>
    public ConcurrentBag<CommerceOffer> Offers { get; } = [];

    /// <summary>Who bought what there.</summary>
    public ConcurrentDictionary<(string Resource, string Subject), DateTimeOffset> Purchases { get; } = [];

    /// <summary>What it answers instead when somebody asks for everything that a person bought.</summary>
    public Func<HttpResponseMessage>? InsteadOfPurchases { get; set; }

    /// <summary>Its marketplace doesn't answer: neither what something costs nor who bought it.</summary>
    public bool MarketplaceDown { get; set; }

    /// <summary>What every workspace's plan has, besides publishing.</summary>
    public HashSet<string> PlanFeatures { get; } = ["ai"];

    /// <summary>How much every workspace can still use.</summary>
    public decimal UsageLeft { get; set; } = 1_000_000;

    /// <summary>What was charged, each with what was held for it.</summary>
    public ConcurrentQueue<(UsageRequest Hold, decimal Quantity)> Charged { get; } = [];

    internal ConcurrentDictionary<string, UsageRequest> Holds { get; } = [];

    /// <summary>How often somebody asked what a workspace may publish.</summary>
    public int PublishingQuestions { get; private set; }

    /// <summary>Accounts doesn't answer who is a member.</summary>
    public bool Down { get; set; }

    private readonly Lock gate = new();
    private readonly List<Workspace> workspaces = [];

    /// <summary>Adds a Team without a publishing right (<see cref="Publish"/> gives it one) and returns its id.</summary>
    public string Team(string slug, string owner, params (string Subject, WorkspaceRole Role)[] members)
    {
        var id = "ws_" + Guid.NewGuid().ToString("N");
        Add(id, slug, slug, "Team", [(owner, WorkspaceRole.Owner), .. members]);
        return id;
    }

    /// <summary>Adds a workspace with an id of the test's choice, without a publishing right.</summary>
    public void Add(string id, string slug, string name, string kind = "Team",
        params (string Subject, WorkspaceRole Role)[] members)
    {
        lock (gate)
            workspaces.Add(new(id, slug, name, kind, members.ToDictionary(m => m.Subject, m => m.Role, StringComparer.Ordinal)));
    }

    /// <summary>The person's Personal workspace.</summary>
    public string Personal(string subject)
    {
        lock (gate)
            return PersonalOf(subject).Id;
    }

    /// <summary>The person's handle: the address of their Personal workspace.</summary>
    public string Handle(string subject)
    {
        lock (gate)
            return PersonalOf(subject).Slug;
    }

    /// <summary>Sets what the workspace may publish: by default everything, paid for good.</summary>
    public void Publish(string id, DateTimeOffset? paidThrough = null, Dictionary<string, int?>? limits = null) =>
        Publishing(id, _ => new(id, true, paidThrough ?? LongPaid, Limits: limits));

    /// <summary>Changes the workspace's publishing right, for example to a lapsed or suspended one.</summary>
    public void Publishing(string id, Func<PublishingEntitlement, PublishingEntitlement> change)
    {
        lock (gate)
        {
            var workspace = workspaces.Single(w => w.Id == id);
            workspace.Publishing = change(workspace.Publishing ?? new(id, false, null));
        }
    }

    public void Join(string id, string subject, WorkspaceRole role)
    {
        lock (gate)
            workspaces.Single(w => w.Id == id).Members[subject] = role;
    }

    public void Leave(string id, string subject)
    {
        lock (gate)
            workspaces.Single(w => w.Id == id).Members.Remove(subject);
    }

    public void Delete(string id)
    {
        lock (gate)
            workspaces.Single(w => w.Id == id).Deleted = true;
    }

    public Task<WorkspaceView?> FindAsync(string subject, string workspaceId, CancellationToken ct = default)
    {
        lock (gate)
            return Task.FromResult(Of(subject).SingleOrDefault(w => w.Id == workspaceId));
    }

    public Task<IReadOnlyList<WorkspaceView>> ListAsync(string subject, CancellationToken ct = default)
    {
        lock (gate)
            return Task.FromResult<IReadOnlyList<WorkspaceView>>([.. Of(subject)]);
    }

    Task<PublishingEntitlement?> IWorkspaceEntitlements.GetAsync(string workspaceId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            PublishingQuestions++;
            return Task.FromResult(Known(workspaceId)?.Publishing);
        }
    }

    Task<WorkspaceMembership?> IWorkspaceMemberships.GetAsync(string workspaceId, string subject,
        CancellationToken cancellationToken)
    {
        if (Down) throw new AccountsUnavailableException(new HttpRequestException("Accounts is down."));
        lock (gate)
            return Task.FromResult(Known(workspaceId)?.Members.TryGetValue(subject, out var role) == true
                ? new WorkspaceMembership(workspaceId, subject, role)
                : null);
    }

    public Task<IReadOnlyDictionary<string, WorkspaceStanding>> GetStandingsAsync(
        IReadOnlyCollection<string> workspaceIds, DateTimeOffset now, CancellationToken ct = default)
    {
        lock (gate)
            return Task.FromResult<IReadOnlyDictionary<string, WorkspaceStanding>>(
                workspaceIds.Distinct(StringComparer.Ordinal).ToDictionary(id => id, id =>
                {
                    var workspace = workspaces.SingleOrDefault(w => w.Id == id);
                    var publishing = workspace?.Publishing;
                    return new WorkspaceStanding(workspace is { Deleted: false } && publishing?.IsActiveAt(now) == true,
                        publishing?.PaidThrough is { } paid && paid <= now ? paid : null,
                        Unconfirmed: workspace is null or { Deleted: true });
                }, StringComparer.Ordinal));
    }

    private Workspace? Known(string id) => workspaces.SingleOrDefault(w => w.Id == id && !w.Deleted);

    private IEnumerable<WorkspaceView> Of(string subject)
    {
        PersonalOf(subject);
        return workspaces.Where(w => !w.Deleted && w.Members.ContainsKey(subject))
            .OrderBy(w => w.Kind == "Personal" ? 0 : 1)
            .Select(w => new WorkspaceView(w.Id, w.Slug, w.Name, w.Kind, w.Members[subject].ToString(),
                w.Publishing?.IsActiveAt(TimeProvider.System.GetUtcNow()) == true, w.Publishing?.PaidThrough));
    }

    private Workspace PersonalOf(string subject)
    {
        if (workspaces.SingleOrDefault(w => w.Kind == "Personal" && w.Members.ContainsKey(subject)) is { } known)
            return known;
        var id = Guid.NewGuid().ToString("N");
        var made = new Workspace("ws_" + id, "p-" + id, "Personal", "Personal",
            new(StringComparer.Ordinal) { [subject] = WorkspaceRole.Owner });
        workspaces.Add(made);
        return made;
    }
}

public static class TestAccountsExtensions
{
    private static HttpResponseMessage Email(this TestAccounts accounts, HttpRequestMessage request)
    {
        if (accounts.EmailStatus is not { } status) return new(HttpStatusCode.ServiceUnavailable);
        using var body = request.Content!.ReadAsStream();
        accounts.Emails.Enqueue((request.RequestUri!.AbsolutePath, JsonSerializer.Deserialize<JsonElement>(body)));
        return StubAccounts.Json($$"""{"status":"{{status}}"}""", HttpStatusCode.Accepted);
    }

    private static HttpResponseMessage Commerce(this TestAccounts accounts, HttpRequestMessage request)
    {
        if (accounts.MarketplaceDown) return new(HttpStatusCode.ServiceUnavailable);
        if (request.Method == HttpMethod.Get)
            return StubAccounts.Json(JsonSerializer.Serialize(new { offers = accounts.Offers }, JsonSerializerOptions.Web));
        using var body = request.Content!.ReadAsStream();
        if (request.RequestUri!.AbsolutePath == "/v1/commerce/purchases")
        {
            var (product, subject) = JsonSerializer.Deserialize<CommercePurchasesRequest>(body, JsonSerializerOptions.Web)!;
            Assert.Equal("ayrport", product);
            return accounts.InsteadOfPurchases?.Invoke() ?? StubAccounts.Json(JsonSerializer.Serialize(new
            {
                resources = accounts.Purchases.Where(bought => bought.Key.Subject == subject).OrderByDescending(bought => bought.Value)
                    .Select(bought => bought.Key.Resource)
            }));
        }
        var asked = JsonSerializer.Deserialize<CommerceAccessRequest>(body, JsonSerializerOptions.Web)!;
        return StubAccounts.Json(JsonSerializer.Serialize(
            new { granted = accounts.Purchases.ContainsKey((asked.Resource, asked.AccountSub)) }));
    }

    private static HttpResponseMessage Plans(this TestAccounts accounts, HttpRequestMessage request)
    {
        var subject = Uri.UnescapeDataString(request.RequestUri!.Segments[3].TrimEnd('/'));
        Assert.Equal(("/v1/accounts/" + Uri.EscapeDataString(subject) + "/workspaces", "?product=ayrport"),
            (request.RequestUri.AbsolutePath, request.RequestUri.Query));
        return StubAccounts.Json(JsonSerializer.Serialize(new
        {
            sub = subject,
            workspaces = accounts.ListAsync(subject).Result.Select(w => new
            {
                id = w.Id, slug = w.Slug, name = w.Name, kind = w.Kind.ToLowerInvariant(), role = w.Role.ToLowerInvariant(), v = 1,
                products = new { ayrport = new { tier = "pro", features = accounts.PlanFeatures, limits = new { }, unlimited = Array.Empty<string>() } }
            })
        }));
    }

    private static HttpResponseMessage Usage(this TestAccounts accounts, HttpRequestMessage request)
    {
        using var body = request.Content?.ReadAsStream();
        if (request.RequestUri!.AbsolutePath == "/v1/usage/reservations")
        {
            var asked = JsonSerializer.Deserialize<UsageRequest>(body!, JsonSerializerOptions.Web)!;
            if (asked.Quantity > accounts.UsageLeft)
                return StubAccounts.Json("""{"type":"usage-limit","status":402,"detail":"No usage left."}""", HttpStatusCode.PaymentRequired);
            var id = "rsv_" + Guid.NewGuid().ToString("N");
            accounts.Holds[id] = asked;
            return StubAccounts.Json(JsonSerializer.Serialize(new UsageReservation(id, DateTimeOffset.UtcNow.AddMinutes(15)), JsonSerializerOptions.Web));
        }
        Assert.True(accounts.Holds.TryRemove(request.RequestUri.Segments[4].TrimEnd('/'), out var hold));
        if (request.RequestUri.Segments[5] == "release") return new(HttpStatusCode.NoContent);
        Assert.Equal("commit", request.RequestUri.Segments[5]);
        accounts.Charged.Enqueue((hold!, JsonSerializer.Deserialize<JsonElement>(body!).GetProperty("quantity").GetDecimal()));
        return StubAccounts.Json("""{"chargedUsd":"0.01"}""");
    }

    /// <summary>
    /// The settings a host needs to start, with every question about workspaces answered by
    /// <paramref name="accounts"/> and nobody reading the feeds of the real service.
    /// </summary>
    public static IWebHostBuilder UseTestAccounts(this IWebHostBuilder builder, TestAccounts accounts)
    {
        foreach (var (key, value) in TestAccounts.Settings)
            builder.UseSetting(key, value);
        return builder.ConfigureTestServices(services =>
        {
            foreach (var reader in services.Where(s => s.ImplementationType is { } type &&
                         (type == typeof(ServingLossConsumer) || type.Name.StartsWith("AccountsWorker", StringComparison.Ordinal) ||
                             type.Name == "NotificationEmailWorker")).ToList())
                services.Remove(reader);
            services.AddSingleton<IWorkspaceDirectory>(accounts)
                .AddSingleton<IWorkspaceEntitlements>(sp => new CatalogEntitlements(accounts,
                    sp.GetService<FoundingCatalogOptions>() ?? new FoundingCatalogOptions()))
                .AddSingleton<IWorkspaceMemberships>(accounts)
                .AddSingleton<IWorkspaceStandings>(accounts)
                .AddSingleton(new WorkspaceClient(new StubAccounts(accounts.Plans).Transport, "ayrport"))
                .AddSingleton(new UsageClient(new StubAccounts(accounts.Usage).Transport, "ayrport", TimeProvider.System))
                .AddSingleton(new CommerceClient(new StubAccounts(accounts.Commerce).Transport, "ayrport"))
                .AddSingleton(new EmailClient(new StubAccounts(accounts.Email).Transport, "ayrport"));
        });
    }
}
