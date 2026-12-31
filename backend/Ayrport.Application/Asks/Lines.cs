namespace Ayrport.Application.Asks;

/// <summary>Compares two texts line by line.</summary>
public static class Lines
{
    /// <summary>Beyond that, a change of a file counts as another file.</summary>
    private const int MaxCells = 16_000_000;

    public static AskedFile Compare(FileChange change)
    {
        var (before, after) = (Of(change.Before), Of(change.After));
        var start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
        var end = 0;
        while (end < before.Length - start && end < after.Length - start && before[^(end + 1)] == after[^(end + 1)]) end++;
        var old = before.AsSpan(start, before.Length - start - end);
        var now = after.AsSpan(start, after.Length - start - end);
        var same = (long)old.Length * now.Length <= MaxCells ? Common(old, now) : 0;
        return new(change.Path, now.Length - same, old.Length - same);
    }

    private static string[] Of(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var lines = text.Split('\n');
        return lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    /// <summary>The length of the longest common subsequence.</summary>
    private static int Common(ReadOnlySpan<string> one, ReadOnlySpan<string> other)
    {
        var row = new int[other.Length + 1];
        foreach (var line in one)
            for (int i = 0, diagonal = 0; i < other.Length; i++)
            {
                var above = row[i + 1];
                row[i + 1] = line == other[i] ? diagonal + 1 : Math.Max(above, row[i]);
                diagonal = above;
            }
        return row[^1];
    }
}
