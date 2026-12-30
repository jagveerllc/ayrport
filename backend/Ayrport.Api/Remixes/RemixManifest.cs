using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.Remixes;

/// <summary>Public metadata only. An offer never includes the editable document or an account identifier.</summary>
public sealed record RemixOffer(Guid? GrantId, Guid SourceGameId, Guid ReleaseId, string Kind, string Title,
    string Slug, string Credit, string TermsVersion, string Terms, string[] Components, string Digest);

/// <summary>Build the same, bounded draft at approval and acceptance. Never open a ZIP, attachment or working draft.</summary>
internal sealed record RemixManifest(string Content, string[] Components)
{
    internal const string Version = "ayrport-remix-v1";
    internal const string Terms =
        "The owner confirms the right to share each listed component and the required credit. " +
        "By accepting, you may make one private editable copy in the selected workspace, adapt it there and publish " +
        "the result free on this installation with that credit. No sale, tips, onward grants, off-site redistribution " +
        "or transfer to AI tools. These limits apply to manual copies and restored versions. Withdrawal stops new copies. " +
        "Existing authorized copies keep these rights subject to these terms and moderation. " +
        "Public access, purchases and downloads alone grant no remix rights.";

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal string Digest(string kind, GameReleaseRecord release) =>
        Sha256(JsonSerializer.Serialize(new
        {
            kind, release.GameId, release.Id, release.Sha256, Components, ContentSha256 = Sha256(Content), Version, Terms
        }));

    internal static RemixManifest? From(string kind, GameReleaseRecord release, ProjectSourceRecord? project)
    {
        if (kind == PublicationKinds.Poem)
        {
            if (release.NativeJson is not { } json || Sha256(json) != release.Sha256 ||
                NativeEdition.Read(json) is not { Text: { } text, Images.Length: 0, AudioId: null }) return null;
            var draft = JsonSerializer.SerializeToElement(new { edition = new { text }, pictures = new { } });
            return StarterContent.Valid(kind, draft) ? new(draft.GetRawText(), ["Poem text"]) : null;
        }

        // The verifier binds the reservation with the same ID to this exact validated output.
        // Only a file-free project has SHA256(content) as its complete input digest.
        if (kind != PublicationKinds.Game || project is null || project.Id != release.Id ||
            project.GameId != release.GameId || project.ReleaseId != release.Id || project.ExpiresAt != null ||
            project.OutputSha256 != release.Sha256 || !WorkDrafts.IsSha256(release.Sha256) ||
            Encoding.UTF8.GetByteCount(project.Content) > WorkDrafts.MaxBytes ||
            Sha256(project.Content) != project.InputSha256) return null;
        try
        {
            var settings = JsonSerializer.Deserialize<JsonElement>(project.Content);
            // CompilerFor checks every field, reference, art pin and limit, rejecting duplicate and unknown properties.
            var kit = GameProject.CompilerFor(settings);
            if (kit is not ("lantern-v1" or "ember-v1") || project.Compiler != kit + "/free") return null;
            var count = settings.GetProperty("levels").GetArrayLength();
            string[] components = kit == "lantern-v1"
                ? ["Lantern v1 settings, seed and jump", $"{count} {(count == 1 ? "level" : "levels")} with names, hints, tiles, entities and rules", "Timed challenge"]
                : ["Ember v1 settings and seed", $"{count} {(count == 1 ? "course" : "courses")} with names, hints, routes, markers and handling", "Timed challenge"];
            return new(JsonSerializer.Serialize(settings), components);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
