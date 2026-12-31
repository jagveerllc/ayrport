using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Startup;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Delivery;

/// <summary>A static test leases the current draft. An edit, cancellation or expiry ends access.
/// No release, live launch, player session or play record is created.</summary>
internal static class ArtifactTests
{
    internal sealed record Start(Guid Revision, string ReleaseRevision);
    private const string HostPrefix = "t-";

    internal static string CookieName(GameDeliverySettings delivery) =>
        delivery.Scheme == "https" ? "__Host-ayrport-test" : "ayrport-test";

    public static void Map(WebApplication app)
    {
        var builds = app.MapGroup("/api/workspaces/{workspaceId}/games/{gameId:guid}/builds").RequireAuthorization();
        builds.MapPost("/compile", ManagedBuild.CompileAsync).LimitLaunches();
        builds.MapPost("", BeginAsync).LimitLaunches();
        builds.MapDelete("/{id:guid}", CancelAsync).LimitDrafts();
    }

    private static string Secret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    private static string Digest(string secret) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(secret)));

    internal static bool Allowed(IServiceProvider services, string workspaceId, string subject) =>
        WebSettings.Read(services).ArtifactStudioEnabled &&
        services.GetRequiredService<FoundingCatalogOptions>().Allows(subject, workspaceId);

    private static async Task<IResult> BeginAsync(string workspaceId, Guid gameId, Start body,
        HttpContext http, DraftAccess access, IDraftStore drafts, AyrportDbContext db,
        GameDeliverySettings settings, TimeProvider clock, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (http.User.AgentId() != null || http.User.IsKey() || http.User.Subject() is not { } subject ||
            !settings.Enabled || !Allowed(http.RequestServices, workspaceId, subject) ||
            await access.OpenAsync(workspaceId, gameId, subject, ct) is not { IsHidden: false, Kind: PublicationKinds.Game })
            return ApiProblems.NotFound();
        var snapshot = await drafts.FindAsync(gameId, ct);
        if (snapshot?.Draft is not { } draft || draft.Revision != body.Revision ||
            snapshot.ReleaseRevision.ToString(CultureInfo.InvariantCulture) != body.ReleaseRevision ||
            draft.ReleaseRevision != body.ReleaseRevision)
            return ApiProblems.Problem(409, "draft-conflict", "Save the current project before testing.");
        if (!ArtifactTestFiles.Current(snapshot, body.Revision, snapshot.ReleaseRevision) || !CanTest(draft)) return ApiProblems.Invalid("Check the entry point, release declaration and assets.");
        var ticket = Secret();
        var run = new ArtifactTestRecord
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, GameId = gameId, Subject = subject,
            Revision = body.Revision, ReleaseRevision = snapshot.ReleaseRevision, TicketHash = Digest(ticket),
            ExpiresAt = clock.GetUtcNow().AddMinutes(15)
        };
        db.ArtifactTests.Add(run);
        await db.SaveChangesAsync(ct);
        var origin = Origin(settings, run.Id);
        return Results.Ok(new { run.Id, embedUrl = origin + "/__launch#ticket=" + ticket, run.ExpiresAt });
    }

    internal static bool CanTest(WorkDraft draft)
    {
        var files = ArtifactOutput.Files(draft.Content)
            .ToDictionary(entry => entry.Path, entry => entry.File, StringComparer.Ordinal);
        if (GamePackageInspector.ReservedPath(files.Keys) != null ||
            files.Keys.Any(p => p.StartsWith("__", StringComparison.Ordinal))) return false;
        var content = ArtifactOutput.DefaultManifest;
        if (files.TryGetValue(GamePackageManifest.FileName, out var declaration))
        {
            if (!declaration.TryGetProperty("text", out var text)) return false;
            content = text.GetString()!;
        }
        else files.Add(GamePackageManifest.FileName, default);
        try
        {
            using var manifest = new MemoryStream(Encoding.UTF8.GetBytes(content));
            var declarations = GamePackageManifest.Parse(manifest, files.Keys);
            bool Nonempty(string path) =>
                !files[path].TryGetProperty("text", out var entry) || entry.GetString() is { Length: > 0 };
            return Nonempty(GamePackageManifest.EntryPoint) &&
                declarations.Samples.All(sample => Nonempty($"previews/{sample.Slug}/index.html"));
        }
        catch (PackageRejectedException) { return false; }
    }

    private static async Task<IResult> CancelAsync(string workspaceId, Guid gameId, Guid id, HttpContext http,
        AyrportDbContext db, CancellationToken ct)
    {
        if (http.User.AgentId() != null || http.User.IsKey() || http.User.Subject() is not { } subject)
            return ApiProblems.NotFound();
        await db.ArtifactTests.Where(r => r.Id == id && r.Subject == subject &&
            r.WorkspaceId == workspaceId && r.GameId == gameId).ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }

    internal static string Origin(GameDeliverySettings settings, Guid id) =>
        new UriBuilder(settings.Scheme, $"{HostPrefix}{id:N}.{settings.RootDomain}", settings.Port ?? -1)
            .Uri.GetLeftPart(UriPartial.Authority);

    public static bool TryHost(GameDeliverySettings delivery, string host, out Guid id)
    {
        id = default;
        return delivery.IsGameHost(host) && host.StartsWith(HostPrefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(host[HostPrefix.Length..host.IndexOf('.')], "N", out id);
    }

    public static async Task ServeAsync(HttpContext http, GameDeliverySettings delivery, Guid id)
    {
        var request = http.Request;
        var response = http.Response;
        response.StatusCode = StatusCodes.Status404NotFound;
        response.Headers.CacheControl = "private, no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers.XContentTypeOptions = "nosniff";
        if (request.Headers.ContainsKey("Service-Worker") || request.Headers["Sec-Fetch-Dest"] == "serviceworker" ||
            request.Method is not ("GET" or "HEAD" or "POST")) return;
        var origin = Origin(delivery, id);
        if (request.Path == "/__launch" && request.Method == "GET")
        {
            var nonce = Secret();
            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = "text/html; charset=utf-8";
            response.Headers.ContentSecurityPolicy = $"default-src 'none'; script-src 'nonce-{nonce}'; " +
                $"connect-src 'self'; frame-ancestors {delivery.AppOrigin}; base-uri 'none'; form-action 'none'";
            await response.WriteAsync($$"""
                <!doctype html><meta charset=utf-8><title>Private test</title>
                <p>Opening the test…</p><script nonce="{{nonce}}">
                const ticket = new URLSearchParams(location.hash.slice(1)).get('ticket');
                history.replaceState(null, '', '/__launch');
                fetch('/__session', {method:'POST', headers:{'Ayrport-Test': ticket} })
                  .then(result => { if (!result.ok) throw Error(); location.replace('/index.html'); })
                  .catch(() => { document.querySelector('p').textContent='This test ended. Run it again in Studio.'; });
                </script>
                """, http.RequestAborted);
            return;
        }

        var services = http.RequestServices;
        var db = services.GetRequiredService<AyrportDbContext>();
        var clock = services.GetRequiredService<TimeProvider>();
        var ct = http.RequestAborted;
        var redeem = request.Method == "POST";
        var token = redeem ? request.Headers["Ayrport-Test"].ToString() : request.Cookies[CookieName(delivery)];
        if (token is not { Length: 64 } || !token.All(char.IsAsciiHexDigitLower) ||
            redeem && (request.Path != "/__session" || request.Headers.Origin != origin)) return;
        // Before the first question to the database: anyone can send a well-formed token.
        if (!services.GetRequiredService<SubjectRateLimits>().TryRequestFile(RateLimits.Partition(null, http)))
        {
            response.StatusCode = StatusCodes.Status429TooManyRequests;
            return;
        }
        var hash = Digest(token);
        var now = clock.GetUtcNow();
        var matches = db.ArtifactTests.Where(r => r.Id == id && r.ExpiresAt > now &&
            (redeem ? r.SessionHash == null && r.TicketHash == hash : r.SessionHash == hash));
        var run = await matches.AsNoTracking().SingleOrDefaultAsync(ct);
        if (run == null || !Allowed(services, run.WorkspaceId, run.Subject) ||
            await services.GetRequiredService<DraftAccess>().OpenAsync(run.WorkspaceId, run.GameId, run.Subject, ct)
                is not { IsHidden: false, Kind: PublicationKinds.Game }) return;
        if (!redeem)
        {
            response.StatusCode = StatusCodes.Status200OK;
            await ArtifactTestFiles.ServeAsync(http, delivery, run, ct);
            // Redeeming a ticket alone does not mean the browser accepted the partitioned
            // session cookie. Only a complete document response counts as a delivered test.
            if (run.ServedAt == null && HttpMethods.IsGet(request.Method) &&
                request.Path.Value is "/" or "/index.html" && response.StatusCode == StatusCodes.Status200OK)
            {
                var served = clock.GetUtcNow();
                await matches.Where(r => r.ServedAt == null && r.ExpiresAt > served)
                    .ExecuteUpdateAsync(set => set.SetProperty(r => r.ServedAt, served), ct);
            }
            return;
        }
        var session = Secret();
        var sessionHash = Digest(session);
        if (await matches.ExecuteUpdateAsync(set => set.SetProperty(r => r.SessionHash, sessionHash), ct) != 1) return;
        response.Cookies.Append(CookieName(delivery), session, GameDeliveryEndpoints.SessionCookieOptions(delivery, run.ExpiresAt));
        response.StatusCode = StatusCodes.Status204NoContent;
    }
}
