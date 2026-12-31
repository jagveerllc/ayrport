using System.Net;
using System.Net.Http.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Discussion;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime.Keys;

namespace Ayrport.Tests.Api;

public sealed class FoundingCatalogTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private string? workspace;
    private string? automation;
    private bool delegated;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private Dictionary<string, string?> Settings(string connection)
    {
        Dictionary<string, string?> settings = new()
        {
            ["ConnectionStrings:Database"] = connection,
            ["FoundingCatalog:Enabled"] = "true",
            ["FoundingCatalog:PublisherSubjects:0"] = "founder",
            ["Storage:Mode"] = "local", ["Storage:Root"] = root,
            ["WorkDelivery:Enabled"] = "true", ["WorkDelivery:Scheme"] = "https",
            ["WorkDelivery:RootDomain"] = "games.example.test", ["WorkDelivery:AppOrigin"] = "https://app.example.test"
        };
        if (workspace != null) settings["FoundingCatalog:WorkspaceIds:0"] = workspace;
        if (automation != null) settings["FoundingCatalog:AutomationIds:0"] = automation;
        if (delegated)
        {
            settings["Administration:Enabled"] = "true";
            settings["Administration:Subjects:0"] = "outsider";
            settings["Administration:SigningKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            settings["Operator:Subjects:0"] = "outsider";
        }
        return settings;
    }

    private Task<TeamPeople> People() => TeamPeople.CreateAsync((connection, subject, claims) =>
        new AyrportApiFactory(Settings(connection), configure: builder => builder.UseTestSubject(subject, claims)));

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Workspace_publisher_and_named_automation_are_independent_checks(bool delegateOperators)
    {
        delegated = delegateOperators;
        await using var people = await People();
        workspace = people.Accounts.Team("founders", "founder", ("outsider", WorkspaceRole.Member));
        var other = people.Accounts.Team("other", "founder");
        people.Accounts.Publish(workspace);
        people.Accounts.Publish(other);
        using var owner = people.As("founder");
        using var outsider = people.As("outsider");
        var allowed = $"/api/workspaces/{workspace}/works";
        var denied = $"/api/workspaces/{other}/works";
        static async Task<HttpStatusCode> Create(HttpClient client, string path, string slug) =>
            (await client.PostAsJsonAsync(path, new { slug, title = "Starlight" })).StatusCode;
        static async Task<bool> CanPublish(HttpClient client, string id) =>
            (await client.GetFromJsonAsync<WorkspaceView[]>("/api/workspaces"))!.Single(w => w.Id == id).CanPublish;
        Assert.True(await CanPublish(owner, workspace));
        Assert.False(await CanPublish(outsider, workspace));
        Assert.False(await CanPublish(owner, other));
        Assert.Equal(HttpStatusCode.NotFound, await Create(owner, denied, "other"));
        Assert.Equal(HttpStatusCode.NotFound, await Create(outsider, allowed, "outside"));
        Assert.Equal(HttpStatusCode.Created, await Create(owner, allowed, "approved"));

        var key = await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write);
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        using var agent = host.ClientFor(key);
        Assert.Equal(HttpStatusCode.NotFound, await Create(agent, allowed, "automated"));
        automation = key.Key.Id.ToString();
        await using var approved = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        using var machine = approved.ClientFor(key);
        Assert.Equal(HttpStatusCode.Created, await Create(machine, allowed, "automated"));
    }

    [PostgresFact]
    public async Task Revoking_the_last_workspace_closes_existing_public_links_and_keeps_owner_withdrawal()
    {
        await using var people = await People();
        workspace = people.Accounts.Team("founders", "founder");
        people.Accounts.Publish(workspace);
        var id = workspace;
        await using var db = people.Db();
        var work = await PlayableWorks.SeedAsync(db, id, WorkAudience.Public);
        var cover = await PlayableWorks.PictureAsync(db, work);
        var pages = $"/api/pages/titles/{work}";
        var path = $"/api/works/{work}";
        using var guest = people.Anonymous();
        foreach (var link in new[] { pages, pages + "/preview", path })
            Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(link)).StatusCode);
        (await guest.PostAsync(path + "/launch", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/api/jams")).StatusCode);
        var comments = (await guest.GetFromJsonAsync<CommentPage>(path + "/comments"))!;
        Assert.False(comments.Enabled);
        Assert.Empty(comments.Items);
        using var member = people.As("founder");
        Assert.Equal(HttpStatusCode.NotFound, (await member.PostAsJsonAsync(path + "/comments",
            new { text = "New", clientRequestId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/api/upload-links")).StatusCode);

        workspace = null;
        using var revoked = people.Anonymous();
        foreach (var link in new[] { pages, pages + "/preview", path, $"{path}/media/{cover}/preview" })
            Assert.Equal(HttpStatusCode.NotFound, (await revoked.GetAsync(link)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await revoked.PostAsync(path + "/launch", null)).StatusCode);
        using var owner = people.As("founder");
        var publication = $"/api/workspaces/{id}/works/{work}/publication";
        (await owner.PutAsJsonAsync(publication, new { published = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync(publication, new { published = true })).StatusCode);
    }

    [Fact]
    public void Empty_lists_and_unnamed_automation_never_grant_publication()
    {
        var policy = new FoundingCatalogOptions { Enabled = true };
        Assert.False(policy.Allows("founder", "work"));
        policy.WorkspaceIds = ["work"];
        Assert.False(policy.Allows("founder", "work"));
        policy.PublisherSubjects = ["founder"];
        Assert.False(policy.Allows("founder", "work", "key"));
        Assert.False(policy.Allows("Founder", "work"));
        Assert.True(policy.Allows("founder", "work"));
        policy.AutomationIds = [" key"];
        Assert.True(new FoundingCatalogValidator().Validate(null, policy).Failed);
    }
}
