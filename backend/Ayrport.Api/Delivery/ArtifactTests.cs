using System.Globalization;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Startup;
using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Format;
using Ayrport.Infrastructure.Database;
using Ayrport.Infrastructure.Works;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Delivery;

/// <summary>
/// A maker tries the draft before a version is made of it, at an address of its own and with the rules of a published work. An
/// edit, cancellation or expiry ends access. No release, live launch, player session or play record is created.
/// </summary>
internal static class ArtifactTests
{
    internal sealed record Start(Guid Revision, string ReleaseRevision);
    private const string HostPrefix = "t-";

    public static void Map(WebApplication app)
    {
        var builds = app.MapGroup("/api/workspaces/{workspaceId}/works/{workId:guid}/builds").RequireAuthorization();
        builds.MapPost("/compile", ManagedBuild.CompileAsync).LimitLaunches();
        builds.MapPost("", BeginAsync).LimitLaunches();
        builds.MapDelete("/{id:guid}", CancelAsync).LimitDrafts();
    }

    internal static bool Allowed(IServiceProvider services, string workspaceId, string subject) =>
        WebSettings.Read(services).ArtifactStudioEnabled &&
        services.GetRequiredService<FoundingCatalogOptions>().Allows(subject, workspaceId);

    private static async Task<IResult> BeginAsync(string workspaceId, Guid workId, Start body,
        HttpContext http, DraftAccess access, IDraftStore drafts, AyrportDbContext db, ArtifactTestFiles tests,
        WorkDeliverySettings settings, LaunchPages pages, TimeProvider clock, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (http.User.AgentId() != null || http.User.IsKey() || http.User.Subject() is not { } subject ||
            !settings.Enabled || !Allowed(http.RequestServices, workspaceId, subject) ||
            await access.OpenAsync(workspaceId, workId, subject, ct) is not { IsHidden: false })
            return ApiProblems.NotFound();
        if (!long.TryParse(body.ReleaseRevision, NumberStyles.None, CultureInfo.InvariantCulture, out var releaseRevision) ||
            !(await drafts.StateAsync(workId, ct)).Matches(body.Revision, releaseRevision))
            return ApiProblems.Problem(409, "draft-conflict", "Save the current project before testing.");
        if (await tests.FindAsync(http.RequestServices, workId, body.Revision, releaseRevision, ct) is not { } work) return ApiProblems.Invalid("The project isn't ready yet: it needs an ayr.json and the work's own files.");
        var ticket = LaunchTokens.Create();
        var run = new ArtifactTestRecord
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, WorkId = workId, Subject = subject,
            Revision = body.Revision, ReleaseRevision = releaseRevision, TicketHash = LaunchTokens.Hash(ticket),
            ExpiresAt = clock.GetUtcNow().AddMinutes(15)
        };
        db.ArtifactTests.Add(run);
        await db.SaveChangesAsync(ct);
        var origin = Origin(settings, run.Id);
        return Results.Ok(new WorkLaunchDto(run.Id, null, pages.CleanAddress, LaunchPages.Address(origin, ticket), origin, run.ExpiresAt, work.Contents.Entry,
            null, work.Files.Values.Where(file => !settings.SharedLibraries.ContainsKey(file.Sha256)).Sum(file => file.Bytes),
            CanSave: false, null,
            WorkContents.Say(LaunchedContents.Of(work.Contents, work.Fingerprint, preview: false))));
    }

    private static async Task<IResult> CancelAsync(string workspaceId, Guid workId, Guid id, HttpContext http,
        AyrportDbContext db, CancellationToken ct)
    {
        if (http.User.AgentId() != null || http.User.IsKey() || http.User.Subject() is not { } subject)
            return ApiProblems.NotFound();
        await db.ArtifactTests.Where(r => r.Id == id && r.Subject == subject &&
            r.WorkspaceId == workspaceId && r.WorkId == workId).ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }

    internal static string Origin(WorkDeliverySettings settings, Guid id) =>
        new UriBuilder(settings.Scheme, $"{HostPrefix}{id:N}.{settings.RootDomain}", settings.Port ?? -1)
            .Uri.GetLeftPart(UriPartial.Authority);

    public static bool TryHost(WorkDeliverySettings delivery, string host, out Guid id)
    {
        id = default;
        return delivery.IsWorkHost(host) && host.StartsWith(HostPrefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(host[HostPrefix.Length..host.IndexOf('.')], "N", out id);
    }

    /// <summary>Trades the ticket for a session, once. Null when it has ended.</summary>
    public static async Task<WorkSession?> RedeemAsync(HttpContext http, Guid id, string? ticket, CancellationToken ct)
    {
        if (!LaunchTokens.IsWellFormed(ticket)) return null;
        var (hash, session) = (LaunchTokens.Hash(ticket!), LaunchTokens.Create());
        var db = http.RequestServices.GetRequiredService<AyrportDbContext>();
        if (await FindAsync(http, id, run => run.SessionHash == null && run.TicketHash == hash, ct) is not { } run) return null;
        var stored = LaunchTokens.Hash(session);
        return await db.ArtifactTests.Where(r => r.Id == id && r.SessionHash == null)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.SessionHash, stored), ct) == 1
            ? new(session, run.ExpiresAt) : null;
    }

    public static async Task<IResult> SendAsync(string? path, Guid id, HttpContext http, WorkDeliverySettings delivery, CancellationToken ct)
    {
        // Before the first question to the database: anyone can send a well-formed token.
        if (!http.RequestServices.GetRequiredService<SubjectRateLimits>().TryRequestFile(RateLimits.Partition(null, http)))
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        var token = WorkDeliveryEndpoints.SessionOf(http.Request, delivery);
        if (path is null || !LaunchTokens.IsWellFormed(token)) return ApiProblems.NotFound();
        var hash = LaunchTokens.Hash(token!);
        TestWork? work;
        try
        {
            work = await FindAsync(http, id, run => run.SessionHash == hash, ct) is { } run
                ? await http.RequestServices.GetRequiredService<ArtifactTestFiles>()
                    .FindAsync(http.RequestServices, run.WorkId, run.Revision, run.ReleaseRevision, ct) : null;
        }
        // It was right when the test began, so this is another draft.
        catch (RuleException) { return ApiProblems.NotFound(); }
        if (work?.Files.GetValueOrDefault(path) is not { } file) return ApiProblems.NotFound();
        if (ReleaseFiles.SharedAddress(delivery, http.Request, file.Sha256, file.Bytes, file.Type) is { } shared &&
            await http.RequestServices.GetRequiredService<SharedLibraryStore>().HasAsync(file.Sha256, ct))
            return ReleaseFiles.SharedCopy(http, shared);

        if (!ByteRange.TryRead(http, $"\"{file.Sha256}\"", file.Bytes, out var range))
            return Results.StatusCode(StatusCodes.Status416RangeNotSatisfiable);
        http.Response.Headers.ContentSecurityPolicy = delivery.ContentPolicy;
        var (start, bytes) = ByteRange.Describe(http.Response, WorkHeaders.Answer(file.Type), file.Bytes, range);
        if (HttpMethods.IsHead(http.Request.Method)) return Results.Empty;
        if (file.Text is { } text) await http.Response.Body.WriteAsync(text.AsMemory((int)start, (int)bytes), ct);
        else await http.RequestServices.GetRequiredService<IDraftFiles>()
            .CopyAsync(file.Stored, http.Response.Body, ct, range?.Start, range?.End);
        return Results.Empty;
    }

    private static async Task<ArtifactTestRecord?> FindAsync(HttpContext http, Guid id,
        System.Linq.Expressions.Expression<Func<ArtifactTestRecord, bool>> token, CancellationToken ct)
    {
        var services = http.RequestServices;
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        return await services.GetRequiredService<AyrportDbContext>().ArtifactTests.AsNoTracking()
                .Where(run => run.Id == id && run.ExpiresAt > now).SingleOrDefaultAsync(token, ct) is { } run &&
            Allowed(services, run.WorkspaceId, run.Subject) &&
            await services.GetRequiredService<DraftAccess>().OpenAsync(run.WorkspaceId, run.WorkId, run.Subject, ct)
                is { IsHidden: false } ? run : null;
    }
}
