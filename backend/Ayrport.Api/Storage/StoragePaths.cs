using Microsoft.Extensions.Options;

namespace Ayrport.Api.Storage;

/// <summary>Filesystem layout for local storage; hosted storage uses object capabilities.</summary>
public sealed class StoragePaths(IOptions<StorageOptions> options, IHostEnvironment environment)
{
    public string Root { get; } = ResolveRoot(options.Value, environment);

    public string Upload(Guid id) => Path.Combine(Root, "uploads", id.ToString("N") + ".zip");
    public string Parts => Path.Combine(Root, "upload-parts");
    public string Part(Guid id) => Path.Combine(Parts, id.ToString("N"));
    public string Staging(Guid id) => Path.Combine(Root, "staging", id.ToString("N"));
    public string Release(Guid id) => Path.Combine(Root, "releases", id.ToString("N"));

    /// <summary>A release's compressed copies (<see cref="ReleaseEncodings"/>), outside its verified directory.</summary>
    public string Encoded(Guid id) => Path.Combine(Root, "encoded", id.ToString("N"));

    private static string ResolveRoot(StorageOptions options, IHostEnvironment environment)
    {
        var value = options.Root;
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("Storage:Root is required for filesystem storage.");
        return Path.GetFullPath(Path.IsPathRooted(value) ? value :
            Path.Combine(environment.ContentRootPath, value));
    }
}
