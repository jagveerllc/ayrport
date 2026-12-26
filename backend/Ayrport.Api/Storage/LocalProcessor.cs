using System.Diagnostics;

namespace Ayrport.Api.Storage;

/// <summary>
/// Runs <c>Ayrport.Processor</c> as a Development-only child process with an empty environment: no connection
/// string, token or other application setting reaches it.
/// </summary>
public static class LocalProcessor
{
    /// <summary>The configured processor, the one packaged next to the API, or the locally built one.</summary>
    public static string Resolve(ProcessingOptions options, IHostEnvironment environment)
    {
        var packaged = Path.Combine(environment.ContentRootPath, "Ayrport.Processor.dll");
        var processor = Path.GetFullPath(options.ProcessorPath ?? (File.Exists(packaged) ? packaged :
            Path.Combine(environment.ContentRootPath, "..", "Ayrport.Processor", "bin", "Debug",
                "net10.0", "Ayrport.Processor.dll")));
        return File.Exists(processor)
            ? processor
            : throw new FileNotFoundException("The local processor is not built.", processor);
    }

    /// <exception cref="LocalProcessorFailedException">The processor failed, or ran past <paramref name="timeout"/>.
    /// </exception>
    public static async Task RunAsync(string processor, IEnumerable<string> arguments, string workingDirectory,
        TimeSpan timeout, CancellationToken ct)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory
        };
        start.ArgumentList.Add(processor);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/local/bin:/usr/bin:/bin";
        using var process = Process.Start(start) ?? throw new IOException("The processor could not start.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            ct.ThrowIfCancellationRequested();
            throw new LocalProcessorFailedException("The processor timed out.");
        }
        if (process.ExitCode != 0)
            throw new LocalProcessorFailedException("The processor failed.");
    }
}

/// <summary>
/// The local processor exited with an error or ran too long. A package or image it refused is not this: the refusal is
/// in its output.
/// </summary>
public sealed class LocalProcessorFailedException(string message) : IOException(message);
