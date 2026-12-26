using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Application.Access;
using Ayrport.Application.Retention;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;

namespace Ayrport.Infrastructure.Accounts;

/// <summary>
/// Workspaces, roles and publishing rights, asked from Accounts on every call. Anything but a complete answer is an
/// <see cref="AccountsUnavailableException"/>, so nobody publishes, plays or is a member on a guess.
/// </summary>
public sealed class AccountsWorkspaceAccess(AccountsTransport accounts, AppInstance app)
    : IWorkspaceDirectory, IWorkspaceMemberships, IWorkspaceEntitlements, IWorkspaceStandings
{
    private static readonly string[] RequiredLimits =
        ["games", "published_games", "upload_bytes_mb", "retained_bytes_mb", "monthly_delivery_mb", "members"];
    private static readonly JsonSerializerOptions DecisionJson = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        MaxDepth = 16
    };

    private static bool TryRole(string? raw, out WorkspaceRole role) =>
        Enum.TryParse(raw, true, out role) &&
        string.Equals(Enum.GetName(role), raw, StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<WorkspaceView>> ListAsync(string subject, CancellationToken ct = default)
    {
        var states = await AskAsync<WorkspaceDto[]>("v1/entitlements/workspaces",
            new MemberWorkspacesRequest(app.Id, subject), ct);
        var result = new List<WorkspaceView>(states.Length);
        foreach (var state in states)
        {
            var kind = state?.Kind?.ToLowerInvariant() switch { "personal" => "Personal", "team" => "Team", _ => null };
            if (state is null || kind is null || !TryRole(state.Role, out var role) ||
                string.IsNullOrWhiteSpace(state.WorkspaceId) || string.IsNullOrWhiteSpace(state.Slug) ||
                string.IsNullOrWhiteSpace(state.Name))
                throw Unusable("returned an invalid workspace.");
            result.Add(new(state.WorkspaceId, state.Slug, state.Name, kind, role.ToString(),
                state.CanPublish, state.PaidThrough));
        }
        return result;
    }

    public async Task<WorkspaceView?> FindAsync(string subject, string workspaceId, CancellationToken ct = default) =>
        (await ListAsync(subject, ct)).FirstOrDefault(w => string.Equals(w.Id, workspaceId, StringComparison.Ordinal));

    public async Task<PublishingEntitlement?> GetAsync(string workspaceId, CancellationToken cancellationToken = default) =>
        (await GetManyAsync([workspaceId], cancellationToken)).GetValueOrDefault(workspaceId);

    public async Task<IReadOnlyDictionary<string, PublishingEntitlement?>> GetManyAsync(
        IReadOnlyCollection<string> workspaceIds, CancellationToken cancellationToken = default)
    {
        // availability takes at most 100 workspaces a call.
        var result = new Dictionary<string, PublishingEntitlement?>(StringComparer.Ordinal);
        foreach (var chunk in workspaceIds.Distinct(StringComparer.Ordinal).Chunk(100))
            foreach (var (id, state) in await AvailabilityAsync(chunk, cancellationToken))
                result[id] = Entitlement(state);
        return result;
    }

    /// <summary>Only an explicit workspace deletion starts retirement.</summary>
    public async Task<IReadOnlyDictionary<string, WorkspaceStanding>> GetStandingsAsync(
        IReadOnlyCollection<string> workspaceIds, DateTimeOffset now, CancellationToken ct = default)
    {
        var result = new Dictionary<string, WorkspaceStanding>(StringComparer.Ordinal);
        foreach (var (id, state) in await AvailabilityAsync(workspaceIds, ct))
        {
            result[id] = new WorkspaceStanding(Entitlement(state).IsActiveAt(now),
                state.EndedAt is { } end && end <= now ? end : null,
                Unconfirmed: state.WorkspaceState != "active");
        }
        return result;
    }

    private static PublishingEntitlement Entitlement(AvailabilityDto state) =>
        new(state.WorkspaceId, state.CanServe, state.ValidUntil, state.WorkspaceState == "suspended", state.Limits,
            state.Permanent);

    /// <summary>One <c>availability</c> call for up to 100 workspaces; a malformed answer fails closed.</summary>
    private async Task<IReadOnlyList<(string Id, AvailabilityDto State)>> AvailabilityAsync(
        IReadOnlyCollection<string> workspaceIds, CancellationToken cancellationToken)
    {
        var ids = workspaceIds.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return [];
        if (ids.Length > 100) throw new ArgumentOutOfRangeException(nameof(workspaceIds));
        var response = await AskAsync<AvailabilityDto[]>("v1/entitlements/availability",
            new AvailabilityRequest(app.Id, ids), cancellationToken);
        if (response.Length != ids.Length)
            throw Unusable("answered for another number of workspaces.");
        var states = new Dictionary<string, AvailabilityDto>(StringComparer.Ordinal);
        foreach (var item in response)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.WorkspaceId) ||
                !states.TryAdd(item.WorkspaceId, item) ||
                item.WorkspaceState is not ("active" or "suspended" or "deleted" or "unknown") ||
                (item.WorkspaceState != "active" && (item.PaidThrough != null || item.EndedAt != null)) ||
                (item.CanServe && (item.WorkspaceState != "active" || item.EndedAt is not null ||
                    item.Permanent == item.ValidUntil.HasValue)) ||
                (!item.CanServe && (item.Permanent || item.ValidUntil is not null)))
                throw Unusable("returned inconsistent workspace state.");
        }
        var result = new List<(string, AvailabilityDto)>(ids.Length);
        foreach (var id in ids)
        {
            if (!states.TryGetValue(id, out var state))
                throw Unusable("omitted a workspace availability result.");
            // A null limit is unlimited, so a missing map would lift every limit: malformed, not "no limits" (which
            // is an empty map).
            if (state.Limits is null || state.Limits.Values.Any(limit => limit < 0) ||
                (state.CanServe && RequiredLimits.Any(k => !state.Limits.ContainsKey(k))))
                throw Unusable("returned incomplete workspace limits.");
            result.Add((id, state));
        }
        return result;
    }

    public async Task<WorkspaceMembership?> GetAsync(
        string workspaceId, string subject, CancellationToken cancellationToken = default)
    {
        var result = await FindAsync<ResolveDto>("v1/entitlements/resolve",
            new ResolveEntitlementRequest(app.Id, workspaceId, subject, "publish_games"), cancellationToken);
        if (result is null)
            return null;
        if (result.WorkspaceId != workspaceId || !TryRole(result.Role, out var role))
            throw Unusable("returned an invalid membership.");
        return new WorkspaceMembership(workspaceId, subject, role);
    }

    private async Task<T> AskAsync<T>(string path, object body, CancellationToken ct) where T : class =>
        await FindAsync<T>(path, body, ct) ?? throw Unusable("answered 404.");

    /// <summary>The answer, or null for a 404.</summary>
    private async Task<T?> FindAsync<T>(string path, object body, CancellationToken ct) where T : class
    {
        using var response = await accounts.SendAsync(HttpMethod.Post, path, body, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode != HttpStatusCode.OK) throw Unusable($"answered {(int)response.StatusCode}.");
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(DecisionJson, ct) ?? throw Unusable("answered nothing.");
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            throw new AccountsUnavailableException(error);
        }
    }

    private static AccountsUnavailableException Unusable(string how) => new(new HttpRequestException("Accounts " + how));

    private sealed record AvailabilityDto(string WorkspaceId,
        [property: JsonRequired] bool CanServe,
        Dictionary<string, int?>? Limits, DateTimeOffset? PaidThrough, DateTimeOffset? ValidUntil,
        string? WorkspaceState, bool Permanent, DateTimeOffset? EndedAt);
    private sealed record ResolveDto(string WorkspaceId, string Role);
    private sealed record WorkspaceDto(string WorkspaceId, string Slug, string Name, string? Kind,
        string Role, bool CanPublish, DateTimeOffset? PaidThrough);
}
