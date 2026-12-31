using System.Globalization;
using System.Text.Json;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Jagveer.Platform.Runtime.SignIn;

namespace Ayrport.Api.Delivery;

/// <summary>The API sends one immutable, authorized input to the build gateway.
/// It never starts a compiler, accepts a destination from a project or extracts an output archive.</summary>
internal static class ManagedBuild
{
    private static readonly SemaphoreSlim Slots = new(2, 2);

    public static async Task<IResult> CompileAsync(string workspaceId, Guid workId, ArtifactTests.Start body,
        HttpContext http, DraftAccess access, IDraftStore drafts, BuildGateway gateway,
        BuildInput source, BuildTurns turns, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        if (!gateway.Enabled || http.User.AgentId() != null || http.User.IsKey() ||
            http.User.Subject() is not { } subject || !ArtifactTests.Allowed(http.RequestServices, workspaceId, subject) ||
            await access.OpenAsync(workspaceId, workId, subject, ct) is not { IsHidden: false })
            return ApiProblems.NotFound();
        var snapshot = await drafts.FindAsync(workId, ct);
        if (snapshot?.Draft is not { } draft || draft.Revision != body.Revision ||
            snapshot.ReleaseRevision.ToString(CultureInfo.InvariantCulture) != body.ReleaseRevision ||
            draft.ReleaseRevision != body.ReleaseRevision) return Changed();
        if (WorkProject.Build(draft.Content) is not { } build || !WorkProject.MatchesFiles(draft.Content, draft.Files))
            return ApiProblems.Invalid("There is nothing to build: the project has no source/ whose kind Studio builds.");
        using var turn = turns.Begin(subject, out var refusal);
        if (turn is null) return Busy(refusal);
        if (!await Slots.WaitAsync(0, ct)) return Busy();
        async Task<bool> CurrentAsync(CancellationToken token) =>
            (await drafts.StateAsync(workId, token)).Matches(body.Revision, snapshot.ReleaseRevision) &&
            await access.OpenAsync(workspaceId, workId, subject, token) is { IsHidden: false };

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            var token = timeout.Token;
            await using var input = BuildGateway.Scratch();
            if (!await source.WriteAsync(input, workId, Input(draft.Content, build), token)) return Changed();
            if (!await CurrentAsync(token)) return Changed();
            // The builder works on when the person goes away, so this waits for its answer all the same, for as long as the client does.
            // Until then it stays their turn.
            using var reply = await gateway.SendAsync(build.Recipe, input, CancellationToken.None);
            if (reply.StatusCode == System.Net.HttpStatusCode.TooManyRequests) return Busy();
            if (reply is { StatusCode: System.Net.HttpStatusCode.UnprocessableEntity, Content.Headers: { ContentType.MediaType: "text/plain", ContentLength: > 0 and <= 8192 } })
                return Failed(await reply.Content.ReadAsStringAsync(token));
            if (!BuildGateway.IsArchive(reply)) return Failed();
            if (!await CurrentAsync(token)) return Changed();
            http.Response.ContentType = "application/zip";
            http.Response.Headers.ContentDisposition = "attachment; filename=build.zip";
            http.Response.ContentLength = reply.Content.Headers.ContentLength;
            await reply.Content.CopyToAsync(http.Response.Body, token);
            return Results.Empty;
        }
        catch (Exception error) when (!http.Response.HasStarted && !ct.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or IOException) { return Failed(); }
        finally { Slots.Release(); }
    }

    /// <summary>
    /// The source part as a folder of its own, with what the maker gives beside it: <c>ayr.json</c>, the cover, texts of licenses.
    /// Of two files with one name it has the one of the source, but for <c>ayr.json</c>.
    /// </summary>
    internal static IEnumerable<(string Name, JsonElement File)> Input(JsonElement project, WorkBuild build)
    {
        var source = WorkProject.Files(project)
            .Where(file => file.Path.StartsWith(WorkProject.Source, StringComparison.Ordinal) && file.Path != WorkProject.SourceList)
            .Select(file => (Name: file.Path[WorkProject.Source.Length..], file.File)).Where(file => file.Name != WorkProject.Contents).ToArray();
        var names = source.Select(file => file.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return source.Concat(WorkProject.Files(project).Where(file => !file.Path.StartsWith(WorkProject.Source, StringComparison.Ordinal) &&
            !build.Made.Contains(file.Path) && !names.Contains(file.Path)));
    }

    private static IResult Busy(string reason = "The builders are busy. Try again shortly.") => ApiProblems.Problem(429, "build-busy", reason);
    private static IResult Changed() => ApiProblems.Problem(409, "draft-conflict", "The project changed. Test the latest draft.");

    /// <param name="reason">What the builder says is wrong with the project, for its maker. The project can have written it, so it is only text.</param>
    private static IResult Failed(string reason = "The build failed. Check your project and try again.") =>
        ApiProblems.Problem(422, "build-failed", reason);
}
