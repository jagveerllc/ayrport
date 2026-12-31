using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.Delivery;

/// <summary>Only for authenticated test sessions on a fresh origin. No release, play or player state is created.</summary>
internal static class ArtifactTestFiles
{
    internal static bool MayRead(HttpRequest request, string path) =>
        (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) &&
        !request.Headers.ContainsKey("Service-Worker") &&
        request.Headers["Sec-Fetch-Dest"].ToString() is not ("serviceworker" or "worker" or "sharedworker") &&
        !path.StartsWith("__", StringComparison.Ordinal) &&
        GamePackageInspector.ReservedPath([path]) is null;

    internal static bool Current(DraftSnapshot? snapshot, Guid revision, long releaseRevision) =>
        snapshot?.Draft is { } draft && snapshot.ReleaseRevision == releaseRevision && draft.Revision == revision &&
        draft.ReleaseRevision == releaseRevision.ToString(CultureInfo.InvariantCulture) &&
        ArtifactOutput.Ready(draft.Content) &&
        ArtifactProject.MatchesFiles(draft.Content, draft.Files);

    public static async Task ServeAsync(HttpContext http, GameDeliverySettings delivery, ArtifactTestRecord run,
        CancellationToken ct)
    {
        LaunchPages.Protect(http);
        var response = http.Response;
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        response.Headers.ContentSecurityPolicy = $"default-src 'none'; frame-ancestors {delivery.AppOrigin}; " +
            "script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; " +
            "connect-src 'self' data: blob:; media-src 'self' data: blob:; img-src 'self' data: blob:; " +
            "font-src 'self' data:; worker-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none'; " +
            "object-src 'none'; sandbox allow-scripts allow-same-origin";

        response.StatusCode = StatusCodes.Status404NotFound;
        if (http.Request.Path.Value is not { Length: > 0 } raw || raw[0] != '/') return;
        var path = raw == "/" ? GamePackageManifest.EntryPoint : raw[1..];
        if (!MayRead(http.Request, path)) return;

        var drafts = http.RequestServices.GetRequiredService<IDraftStore>();
        var snapshot = await drafts.FindAsync(run.GameId, ct);
        if (!Current(snapshot, run.Revision, run.ReleaseRevision)) return;
        var source = ArtifactOutput.Files(snapshot!.Draft!.Content)
            .FirstOrDefault(entry => entry.Path == path).File;

        byte[]? text = null;
        DraftFile? file = null;
        var hash = "";
        var blobs = http.RequestServices.GetRequiredService<IDraftFiles>();
        if (source.ValueKind == JsonValueKind.Undefined)
        {
            if (path != GamePackageManifest.FileName) return;
            text = Encoding.UTF8.GetBytes(ArtifactOutput.DefaultManifest);
        }
        else if (!source.TryGetProperty("sha256", out var digest))
            text = Encoding.UTF8.GetBytes(source.GetProperty("text").GetString()!);
        else
        {
            hash = digest.GetString()!;
            var now = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
            file = blobs.Enabled ? await drafts.FileAsync(run.GameId, hash, now, ct) : null;
            if (file is null) return;
        }

        if (text is not null) hash = Convert.ToHexStringLower(SHA256.HashData(text));
        var size = file?.Bytes ?? text!.Length;
        if (!ByteRange.TryRead(http, $"\"{hash}\"", size, out var range)) return;
        var (start, bytes) = ByteRange.Describe(response, ArtifactMime.For(path), size, range);
        if (HttpMethods.IsHead(http.Request.Method)) return;
        if (file is null) await response.Body.WriteAsync(text.AsMemory((int)start, (int)bytes), ct);
        else await blobs.CopyAsync(file.Id, response.Body, ct, range?.Start, range?.End);
    }
}
