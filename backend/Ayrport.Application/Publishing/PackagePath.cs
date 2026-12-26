using System.Text;

namespace Ayrport.Application.Publishing;

/// <summary>Which paths a release may hold, for everything that reads, stores or serves one.</summary>
public static class PackagePath
{
    public const int MaxLength = 512;

    /// <summary>In UTF-8: a bucket's object name holds 1,024 bytes, the release's own prefix included.</summary>
    public const int MaxBytes = 900;

    /// <summary>One name of the path in UTF-8, as file systems allow.</summary>
    public const int MaxNameBytes = 255;

    public static bool IsSafe(string path, bool directory = false)
    {
        if (string.IsNullOrEmpty(path) || path.Length > MaxLength || Encoding.UTF8.GetByteCount(path) > MaxBytes ||
            path.StartsWith('/') || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl))
            return false;
        if (directory && path.EndsWith('/')) path = path[..^1];
        if (path.EndsWith('/')) return false;
        return path.Split('/').All(name => name is not ("" or "." or "..") &&
            Encoding.UTF8.GetByteCount(name) <= MaxNameBytes);
    }
}
