using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.Remixes;

/// <summary>Public metadata only. An offer never includes the editable document or an account identifier.</summary>
public sealed record RemixOffer(Guid? GrantId, Guid SourceWorkId, Guid ReleaseId, string Title,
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

    internal string Digest(WorkReleaseRecord release) =>
        Sha256(JsonSerializer.Serialize(new
        {
            release.WorkId, release.Id, release.Sha256, Components, ContentSha256 = Sha256(Content), Version, Terms
        }));

    internal static RemixManifest? From(WorkReleaseRecord release, ProjectSourceRecord? project,
        ProcessedFile[] files)
    {
        // Only a fully public text project may be offered. No build-only files, draft attachments,
        // hidden sources, or generated outputs can become part of a remix.
        if (release.ArtifactJson is null || project is null ||
            project.Id != release.Id || project.WorkId != release.WorkId || project.ReleaseId != release.Id ||
            project.ExpiresAt != null || project.Compiler != "static-v1/full" ||
            project.InputSha256 != Sha256(project.Content) || project.OutputSha256 != release.Sha256 ||
            !WorkDrafts.IsSha256(release.Sha256) || !ArtifactOutput.Matches(project.Compiler, project.Content, files))
            return null;
        using var source = JsonDocument.Parse(project.Content);
        if (!StarterContent.Valid(source.RootElement)) return null;
        return new(project.Content, [$"All {source.RootElement.GetProperty("files").GetArrayLength()} text files of this web artifact"]);
    }
}
