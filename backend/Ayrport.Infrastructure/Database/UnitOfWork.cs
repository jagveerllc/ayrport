using System.Data;
using Ayrport.Application.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Ayrport.Infrastructure.Database;

/// <summary>The request's <see cref="AyrportDbContext"/> as an <see cref="IUnitOfWork"/>.</summary>
public sealed class UnitOfWork(AyrportDbContext db) : IUnitOfWork
{
    public async Task<SaveResult> SaveAsync(SaveConflict handled, CancellationToken ct = default)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return SaveResult.Saved;
        }
        catch (Exception error) when (Conflicts.Of(error, handled) is { } conflict)
        {
            return conflict;
        }
    }

    public async Task<IUnitOfWorkTransaction> BeginAsync(IsolationLevel isolation, CancellationToken ct = default) =>
        new Transaction(await db.Database.BeginTransactionAsync(isolation, ct));

    private sealed class Transaction(IDbContextTransaction transaction) : IUnitOfWorkTransaction
    {
        public async Task<SaveResult> CommitAsync(SaveConflict handled, CancellationToken ct = default)
        {
            try
            {
                await transaction.CommitAsync(ct);
                return SaveResult.Saved;
            }
            catch (Exception error) when (Conflicts.Of(error, handled) is { } conflict)
            {
                return conflict;
            }
        }

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}

/// <summary>PostgreSQL's and EF Core's write conflicts as <see cref="SaveConflict"/>s.</summary>
public static class Conflicts
{
    /// <summary>The conflict <paramref name="error"/> is, when it is one of <paramref name="handled"/>; else null.</summary>
    public static SaveResult? Of(Exception error, SaveConflict handled) => error switch
    {
        DbUpdateConcurrencyException when handled.HasFlag(SaveConflict.Concurrency) =>
            new SaveResult(SaveConflict.Concurrency),
        DbUpdateException { InnerException: PostgresException { SqlState: "23505" } unique }
            when handled.HasFlag(SaveConflict.UniqueViolation) =>
            new SaveResult(SaveConflict.UniqueViolation, unique.ConstraintName),
        PostgresException { SqlState: "40001" } or DbUpdateException { InnerException: PostgresException { SqlState: "40001" } }
            when handled.HasFlag(SaveConflict.SerializationFailure) =>
            new SaveResult(SaveConflict.SerializationFailure),
        _ => null
    };
}
