namespace Ayrport.Application.Publishing;

public sealed record ProcessedFile(string Path, long Bytes, string Sha256);
public sealed record ProcessedPackage(string EntryPoint, string ArchiveSha256,
    IReadOnlyList<ProcessedFile> Files, long TotalBytes)
{
    // Never trust declarations supplied in a processor inventory. Read the verified manifest itself.
    [System.Text.Json.Serialization.JsonIgnore]
    public PackageDeclarations Declarations { get; init; } = PackageDeclarations.Unverified;

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<GameletDeclaration> Gamelets => Declarations.Samples.ToArray();
}
