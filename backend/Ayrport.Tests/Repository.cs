namespace Ayrport.Tests;

/// <summary>The checkout the tests were built from, for tests that compare the code with the docs and the SDK.</summary>
internal static class Repository
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null;
             directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "backend", "Ayrport.slnx")))
                return directory.FullName;
        throw new InvalidOperationException("The repository root (backend/Ayrport.slnx) wasn't found.");
    }
}
