namespace Ayrport.Tests.TestSupport;

/// <summary>
/// A test that needs a real PostgreSQL server. Skipped unless <c>AYRPORT_TEST_POSTGRES</c> holds a connection string
/// for a user that may create databases (docs: CLAUDE.md, "Commands").
/// </summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string EnvironmentVariable = "AYRPORT_TEST_POSTGRES";
    internal const string SkipReason = $"Set {EnvironmentVariable} to a PostgreSQL connection string to run this test.";

    public PostgresFactAttribute()
    {
        if (!IsConfigured) Skip = SkipReason;
    }

    public static bool IsConfigured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariable));

    public static string ServerConnectionString =>
        IsConfigured ? Environment.GetEnvironmentVariable(EnvironmentVariable)! : throw new InvalidOperationException(SkipReason);
}

/// <summary>The theory form of <see cref="PostgresFactAttribute"/>.</summary>
public sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute()
    {
        if (!PostgresFactAttribute.IsConfigured) Skip = PostgresFactAttribute.SkipReason;
    }
}
