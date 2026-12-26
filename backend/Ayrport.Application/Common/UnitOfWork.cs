using System.Data;

namespace Ayrport.Application.Common;

/// <summary>The write conflicts a caller answers itself; any other failure of a save propagates.</summary>
[Flags]
public enum SaveConflict
{
    None = 0,

    /// <summary>A row this request read was changed by another request since (its concurrency token).</summary>
    Concurrency = 1,

    /// <summary>A unique index refused the change; <see cref="SaveResult.Constraint"/> names it.</summary>
    UniqueViolation = 2,

    /// <summary>The database couldn't serialize this transaction with a concurrent one; retrying may succeed.</summary>
    SerializationFailure = 4
}

public sealed record SaveResult(SaveConflict Conflict, string? Constraint = null)
{
    public static SaveResult Saved { get; } = new(SaveConflict.None);

    public bool IsSaved => Conflict == SaveConflict.None;
}

/// <summary>
/// The request's changes to Ayrport's database: every store of one request shares it, so the rows their reads
/// returned for editing (<c>IEditable*</c>) and the rows they added are written together by <see cref="SaveAsync"/>,
/// as one statement batch.
/// </summary>
public interface IUnitOfWork
{
    /// <summary>
    /// Writes the tracked changes. A conflict in <paramref name="handled"/> is returned (nothing was written); any
    /// other failure throws.
    /// </summary>
    Task<SaveResult> SaveAsync(SaveConflict handled, CancellationToken ct = default);

    /// <summary>A transaction around what follows, until <see cref="IUnitOfWorkTransaction.CommitAsync"/>; disposing
    /// it uncommitted rolls back.</summary>
    Task<IUnitOfWorkTransaction> BeginAsync(IsolationLevel isolation, CancellationToken ct = default);
}

public interface IUnitOfWorkTransaction : IAsyncDisposable
{
    /// <summary>Commits; a conflict in <paramref name="handled"/> is returned, any other failure throws.</summary>
    Task<SaveResult> CommitAsync(SaveConflict handled, CancellationToken ct = default);
}
