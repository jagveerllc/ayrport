using Ayrport.Domain.Access;
using Jagveer.Platform.Runtime.Profiles;

namespace Ayrport.Application.Access;

/// <summary>The person or Team that publishes a title, for someone who may see them.</summary>
/// <param name="ForEveryone">
/// Visitors see them too. People also see themselves without a handle and after a moderator hid them.
/// </param>
public sealed record Maker(ProfileSummary Profile, bool ForEveryone)
{
    /// <summary>
    /// How a title names them. Someone's page exists only once they have something public, so only a public title links to
    /// it.
    /// </summary>
    public ProfileSummary NextTo(WorkAudience audience) => Profile.NextTo(audience);
}

/// <summary>What a person or a Team says about themselves on their public page.</summary>
/// <param name="Picture">For <c>/api/pictures/{picture}</c>.</param>
public sealed record MakerPage(string Handle, string? Name, string? Bio, string? Picture);

public static class ProfileLinks
{
    /// <inheritdoc cref="Maker.NextTo"/>
    public static ProfileSummary NextTo(this ProfileSummary profile, WorkAudience audience) =>
        audience == WorkAudience.Public || profile.Handle is null
            ? profile
            : profile with { Handle = null, Name = profile.Name ?? "@" + profile.Handle };

    /// <summary>What a byline says. Null without a name and a handle.</summary>
    public static string? Byline(this ProfileSummary? profile) =>
        profile?.Name ?? (profile?.Handle is { } handle ? "@" + handle : null);

    /// <summary>The byline of a new title: the workspace's public name.</summary>
    public static async Task<string?> BylineAsync(this IMakers makers, string workspaceId, string subject, CancellationToken ct) =>
        (await makers.FindAsync([workspaceId], subject, ct)).GetValueOrDefault(workspaceId)?.Profile.Byline();
}

/// <summary>
/// Who sees whom, the same in every app: not someone without a handle, whom a moderator hid, or with a block either way.
/// Titles that are open to everyone are shown only together with their maker.
/// </summary>
public interface IMakers
{
    /// <summary>Those of these workspaces whom the viewer sees.</summary>
    Task<IReadOnlyDictionary<string, Maker>> FindAsync(IReadOnlyCollection<string> workspaceIds, string? viewer,
        CancellationToken ct = default);

    /// <summary>The page that a visitor finds under this handle, or one that they had before. Null when there is none.</summary>
    Task<MakerPage?> FindPageAsync(string handle, CancellationToken ct = default);

    /// <summary>The workspace that publishes under this handle, or did before, when the viewer sees it.</summary>
    Task<string?> FindWorkspaceAsync(string handle, string? viewer, CancellationToken ct = default);

    /// <summary>
    /// Before a workspace makes something public. The exceptions are the answer: 409 <c>handle-needed</c> without a handle,
    /// 403 <c>profile-hidden</c> after a moderator's decision.
    /// </summary>
    Task RequirePublicAsync(string workspaceId, CancellationToken ct = default);

    /// <summary>The same for what a person makes public themselves: a comment, a collection, their name.</summary>
    Task RequirePublicPersonAsync(string subject, CancellationToken ct = default);
}
