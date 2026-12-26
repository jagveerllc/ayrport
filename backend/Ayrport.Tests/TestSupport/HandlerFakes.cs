using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Tests.TestSupport;

/// <summary>Memberships by workspace and subject, for handler tests; counts its reads and can fail like a control plane.</summary>
public sealed class FakeMemberships : IWorkspaceMemberships
{
    private readonly Dictionary<(string, string), WorkspaceRole> roles = new();

    public Exception? Error { get; set; }
    public int Reads { get; private set; }

    public FakeMemberships With(string workspaceId, string subject, WorkspaceRole role)
    {
        roles[(workspaceId, subject)] = role;
        return this;
    }

    public Task<WorkspaceMembership?> GetAsync(string workspaceId, string subject,
        CancellationToken cancellationToken = default)
    {
        Reads++;
        if (Error is not null)
            throw Error;
        return Task.FromResult(roles.TryGetValue((workspaceId, subject), out var role)
            ? new WorkspaceMembership(workspaceId, subject, role)
            : null);
    }
}

/// <summary>Publishing entitlements by workspace, for handler tests; counts its reads and can fail.</summary>
public sealed class FakeEntitlements : IWorkspaceEntitlements
{
    private readonly Dictionary<string, PublishingEntitlement> values = new(StringComparer.Ordinal);

    public Exception? Error { get; set; }
    public int Reads { get; private set; }

    public FakeEntitlements With(PublishingEntitlement entitlement)
    {
        values[entitlement.WorkspaceId] = entitlement;
        return this;
    }

    public Task<PublishingEntitlement?> GetAsync(string workspaceId, CancellationToken cancellationToken = default)
    {
        Reads++;
        if (Error is not null)
            throw Error;
        return Task.FromResult(values.GetValueOrDefault(workspaceId));
    }
}

public sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

public static class Validators
{
    /// <summary>What the request's first failure tells the caller; null when the request is valid.</summary>
    public static string? MessageOf<T>(IValidator<T> validator, T request)
    {
        var result = validator.Validate(request);
        return result.IsValid ? null : (result.Errors[0].CustomState as ProblemException)?.Message ?? result.Errors[0].ErrorMessage;
    }
}
