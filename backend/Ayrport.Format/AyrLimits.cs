namespace Ayrport.Format;

/// <summary>
/// The largest file that is opened. The default is what every reader has to open (ZIP-16); a website may choose less,
/// as its own rule and not as a fault of the file.
/// </summary>
/// <param name="File">Bytes of the whole file.</param>
/// <param name="Entries">Entries in the ZIP, with <c>mimetype</c> and <c>ayr.json</c>.</param>
/// <param name="Entry">Bytes of one entry after unpacking.</param>
/// <param name="Unpacked">Bytes of all entries after unpacking.</param>
public sealed record AyrLimits(
    long File = 256L * 1024 * 1024,
    int Entries = 2_000,
    long Entry = 256L * 1024 * 1024,
    long Unpacked = 512L * 1024 * 1024)
{
    /// <summary>ZIP-17 and ZIP-18: from the central directory alone, before anything is unpacked.</summary>
    internal void Check(IReadOnlyList<AyrEntry> entries)
    {
        if (entries.Count > Entries)
            throw TooLarge("The file has too many entries.");
        if (entries.FirstOrDefault(entry => entry.Size > Entry) is { } large)
            throw TooLarge("An entry is too large.", large.Name);
        if (entries.Sum(entry => entry.Size) > Unpacked)
            throw TooLarge("The file is too large once it is unpacked.");
    }

    internal static AyrException TooLarge(string message, string? where = null) =>
        new(AyrAnswer.Size, "ZIP-17", message, where);
}
