using Ayrport.Application.Access;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Accounts;

/// <summary>Who publishes what a viewer looks at (<see cref="IMakers"/>), from this instance's copies of the profiles.</summary>
public sealed class Makers(ProfileDirectory people) : IMakers
{
    public async Task<IReadOnlyDictionary<string, Maker>> FindAsync(IReadOnlyCollection<string> workspaceIds,
        string? viewer, CancellationToken ct = default)
    {
        var ids = workspaceIds.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return new Dictionary<string, Maker>();
        return (await (await people.SeenByAsync(viewer, ct)).AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(ct))
            .ToDictionary(p => p.Id, p => new Maker(p.Summary(), p.Handle is not null && !p.Hidden), StringComparer.Ordinal);
    }

    public async Task<MakerPage?> FindPageAsync(string handle, CancellationToken ct = default) =>
        await people.FindAsync(people.KnownTo(null), handle, ct) is { Handle: { } current } page
            ? new(current, page.Name, page.Bio, page.Picture) : null;

    public async Task<string?> FindWorkspaceAsync(string handle, string? viewer, CancellationToken ct = default) =>
        (await people.FindAsync(await people.SeenByAsync(viewer, ct), handle, ct))?.Id;

    public Task RequirePublicAsync(string workspaceId, CancellationToken ct = default) =>
        people.RequirePublicAsync(workspaceId, ct);

    public async Task RequirePublicPersonAsync(string subject, CancellationToken ct = default) =>
        await people.RequirePublicAsync(await people.FindIdAsync(subject, ct) ?? throw new AccountsUnavailableException(), ct);
}

public static class ProfileDirectoryQueries
{
    /// <summary>Everyone whom the person who signs in as <paramref name="subject"/>, or a visitor, sees.</summary>
    public static async Task<IQueryable<Profile>> SeenByAsync(this ProfileDirectory people, string? subject,
        CancellationToken ct) => people.VisibleTo(await people.FindIdAsync(subject, ct));

    public static ProfileSummary Summary(this Profile p) => new(p.Id, p.Kind, p.Handle, p.Name, p.Picture);
}
