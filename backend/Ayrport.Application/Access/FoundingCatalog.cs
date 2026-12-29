using Ayrport.Domain.Access;
using Microsoft.Extensions.Options;

namespace Ayrport.Application.Access;

/// <summary>
/// An optional release restriction, independent of Accounts rights. Workspaces govern what can be served.
/// Publishing additionally requires a named person and, for automation, a named key or connection.
/// </summary>
public sealed class FoundingCatalogOptions
{
    public const string SectionName = "FoundingCatalog";
    public bool Enabled { get; set; }
    public string[] WorkspaceIds { get; set; } = [];
    public string[] PublisherSubjects { get; set; } = [];
    public string[] AutomationIds { get; set; } = [];

    public bool Serves(string workspace) => !Enabled || WorkspaceIds.Contains(workspace, StringComparer.Ordinal);

    public bool Allows(string? subject, string? workspace, string? agent = null) => !Enabled ||
        subject != null && PublisherSubjects.Contains(subject, StringComparer.Ordinal) &&
        (workspace == null || Serves(workspace)) && (agent == null || AutomationIds.Contains(agent, StringComparer.Ordinal));
}

public sealed class FoundingCatalogValidator : IValidateOptions<FoundingCatalogOptions>
{
    public ValidateOptionsResult Validate(string? name, FoundingCatalogOptions options)
    {
        if (!options.Enabled) return ValidateOptionsResult.Success;
        foreach (var (key, ids) in new[]
        {
            (nameof(options.WorkspaceIds), options.WorkspaceIds), (nameof(options.PublisherSubjects), options.PublisherSubjects),
            (nameof(options.AutomationIds), options.AutomationIds)
        })
            if (ids == null || ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Trim() != id || id.Length > 256 ||
                id.Any(char.IsControl)) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
                return ValidateOptionsResult.Fail($"FoundingCatalog:{key} needs distinct, exact IDs.");
        // Empty allowlists deliberately deny all. Removing the last publisher must never reopen the catalog.
        return ValidateOptionsResult.Success;
    }
}

/// <summary>Apply the same restriction at discovery, session renewal and file delivery. Leave retention facts alone.</summary>
public sealed class CatalogEntitlements(IWorkspaceEntitlements accounts, FoundingCatalogOptions policy) : IWorkspaceEntitlements
{
    public Task<PublishingEntitlement?> GetAsync(string workspaceId, CancellationToken cancellationToken = default) =>
        policy.Serves(workspaceId) ? accounts.GetAsync(workspaceId, cancellationToken) : Task.FromResult<PublishingEntitlement?>(null);

    public async Task<IReadOnlyDictionary<string, PublishingEntitlement?>> GetManyAsync(
        IReadOnlyCollection<string> workspaceIds, CancellationToken cancellationToken = default)
    {
        if (!policy.Enabled) return await accounts.GetManyAsync(workspaceIds, cancellationToken);
        var visible = workspaceIds.Where(policy.Serves).Distinct(StringComparer.Ordinal).ToList();
        var grants = await accounts.GetManyAsync(visible, cancellationToken);
        return workspaceIds.Distinct(StringComparer.Ordinal).ToDictionary(id => id,
            id => policy.Serves(id) ? grants.GetValueOrDefault(id) : null, StringComparer.Ordinal);
    }
}
