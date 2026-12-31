using System.Collections.Frozen;

namespace Ayrport.Application.Publishing;

/// <summary>
/// The SDK's files as Ayrport has published them, by SHA-256. Every game that uses the SDK has the same ones, so they are no part of
/// what its maker sells. A file's name says nothing: anybody can call a file of their own like that.
/// </summary>
public static class SdkFiles
{
    // A change of a file adds its new digest here and keeps the old ones, because titles keep the copy they came with.
    private static readonly FrozenSet<string> Published = FrozenSet.ToFrozenSet(
    [
        // ayrport.v2.js
        "b6b44d1f95bbf6773f9764dcfd621a9adf03b5e41bf03900e12630baad4b1444",
        "913f3545b6184cb00c8bcab0e4a9ffcf4b425cad49eb9f72e1256052bcc8e76e",
        // ayrport-godot.v2.js
        "452d495eb113a04bd969b260bf0ffce132a84389acfb447a56e0154774b51f22"
    ], StringComparer.Ordinal);

    public static bool Contains(string sha256) => Published.Contains(sha256);
}
