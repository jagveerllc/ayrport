using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.Remixes;

/// <summary>Public metadata only. An offer never includes the editable document or an account identifier.</summary>
public sealed record RemixOffer(Guid? GrantId, Guid SourceWorkId, Guid ReleaseId, string Title,
    string Slug, string Credit, string TermsVersion, string Terms, string[] Components, string Digest);

/// <summary>What an offer covers, and the draft that a copy starts from.</summary>
internal static class RemixManifest
{
    internal const string Version = "ayrport-remix-v1";
    internal const string Terms =
        "The owner confirms the right to share each listed component and the required credit. " +
        "By accepting, you may make one private editable copy in the selected workspace, adapt it there and publish " +
        "the result free on this installation with that credit. No sale, tips, onward grants, off-site redistribution " +
        "or transfer to AI tools. These limits apply to manual copies and restored versions. Withdrawal stops new copies. " +
        "Existing authorized copies keep these rights subject to these terms and moderation. " +
        "Public access, purchases and downloads alone grant no remix rights.";

    /// <summary>How many works a file can name in <c>basedOn</c>.</summary>
    private const int MaxOrigins = 50;

    /// <summary>A version never changes, so its fingerprint stands for every file of it.</summary>
    internal static string Digest(WorkReleaseRecord release, string[] components) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            release.WorkId, release.Id, release.Fingerprint, components, Version, Terms
        })));

    /// <summary>
    /// What the copy starts from: the same files, with a contents list that names the original. It is another work, so it has no
    /// <c>id</c> or cover yet, and it can't give away the rights that its owner got for this copy alone.
    /// </summary>
    /// <param name="contents">The whole contents list of the original.</param>
    /// <param name="files">Its files but the cover, which have to be text.</param>
    internal static string Copy(JsonElement contents, IReadOnlyDictionary<string, string> files, string title, string maker)
    {
        var original = WorkContents.Read(WorkContents.Keep(contents));
        var list = JsonObject.Create(contents)!.DeepClone().AsObject();
        foreach (var name in new[] { "id", "license", "copyright", "homepage", "date", "changes", "cover", "source" }) list.Remove(name);
        list["version"] = "1.0.0";
        list["title"] = title;
        list["creators"] = new JsonArray(new JsonObject { ["name"] = maker });
        var sources = list["basedOn"] as JsonArray ?? [];
        list.Remove("basedOn");
        sources.Insert(0, JsonSerializer.SerializeToNode(new WorkOrigin(original.Title, original.Creators, original.Id,
            original.License?.Spdx is { } spdx ? new(spdx) : null, original.Homepage), WorkContents.Json));
        // The works at the end are named by those that stay.
        while (sources.Count > MaxOrigins) sources.RemoveAt(sources.Count - 1);
        list["basedOn"] = sources;
        // What somebody said about a file stays with it. The packing fills in the rest.
        list["files"] = new JsonArray([.. list["files"]!.AsArray().Select(file => file!.AsObject()).Where(file =>
            files.ContainsKey((string)file["path"]!)).Select(file => new JsonObject(file.Where(member => member.Key is not ("size" or "sha256"))
                .Select(member => KeyValuePair.Create(member.Key, member.Value?.DeepClone()))))]);
        return JsonSerializer.Serialize(new
        {
            files = files.Select(file => new { path = file.Key, text = file.Value })
                .Prepend(new { path = WorkProject.Contents, text = list.ToJsonString(WorkContents.Json) })
        }, WorkContents.Json);
    }
}
