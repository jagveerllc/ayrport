using Ayrport.Api.Startup;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// The files of a <see cref="PendingWork"/>, sent with its link alone: from the page behind the link, from the box in a
/// chat, or from an assistant's shell. The link adds the files that were asked for to one title and does nothing else. It
/// never publishes a version, and it ends after an hour.
/// </summary>
public static class UploadLinkEndpoints
{
    public const string Path = "/api/upload-links";
    public const string Header = "X-Upload-Link";

    /// <param name="Kind">See <see cref="WorkFileKinds"/>.</param>
    /// <param name="Role">What a picture is for a game or story; null for the files of a version.</param>
    private sealed record FileView(string Kind, string? Role, string? Description, bool Received);

    /// <param name="Artwork">The files are pictures for the listing, not a version that waits for its publication.</param>
    private sealed record LinkView(string Kind, string Title, bool Artwork, string State, string? Problem, DateTimeOffset EndsAt,
        IEnumerable<FileView> Files);

    public static void MapUploadLinkEndpoints(this WebApplication app)
    {
        var instance = app.Services.GetRequiredService<InstanceConfiguration>();
        if (!instance.Enabled("publishing") || !instance.Enabled("processing")) return;
        // A chat shows its box on an origin of its own. The link is the only credential, and no browser adds it by itself.
        var group = app.MapGroup(Path).RequireCors(cors => cors.AllowAnyOrigin().WithHeaders(Header, "Content-Type")
            .WithMethods("GET", "POST"));
        group.MapGet("", async (HttpContext http, ISender sender, CancellationToken ct) =>
            await FindAsync(http, sender, ct) is { } work ? Results.Ok(View(work)) : Ended()).LimitCatalog();
        group.MapPost("/files/{index:int}", async (int index, HttpContext http, ISender sender, WorkFiles files,
            CancellationToken ct) => await FindAsync(http, sender, ct) is { } work
            ? Results.Ok(View(await files.TakeAsync(work, index, http.Request.Body, http.Request.ContentLength, ct))) : Ended())
            .LimitMediaUploads().WithMetadata(new RequestSizeLimitAttribute(GamePackageInspector.MaxArchiveBytes + 1));
    }

    private static Task<PendingWork?> FindAsync(HttpContext http, ISender sender, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return sender.Send(new FindWorkByLinkQuery(http.Request.Headers[Header].ToString()), ct);
    }

    private static LinkView View(PendingWork work) => new(work.Kind, work.Title, work.Plan.Artwork, work.State.ToString(),
        work.Problem, work.LinkEndsAt,
        work.Plan.Files.Select(file => new FileView(file.Kind, file.Role, file.AltText, file.Id is not null)));

    private static IResult Ended() => ApiProblems.Problem(404, "upload-link-ended",
        "This upload link has ended. Go back to your chat and ask for a new one.");
}
