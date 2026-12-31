using Ayrport.Domain.Media;
using Ayrport.Processor;
using Ayrport.Application.Publishing;

if (!GamePackageManifest.Compatible(Environment.GetEnvironmentVariable("ArtifactProtocol__Version")))
{
    Console.Error.WriteLine("ArtifactProtocol:Version must match the installed release schema.");
    return 1;
}
if (args is ["--artifact-protocol"])
{
    Console.WriteLine(GamePackageManifest.ArtifactSchemaVersion);
    return 0;
}

if (args.Length is 4 or 6 && args[0] is "--audio" or "--audio-remote")
{
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        int? start = args.Length == 6 ? int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture) : null;
        int? duration = args.Length == 6 ? int.Parse(args[5], System.Globalization.CultureInfo.InvariantCulture) : null;
        if (args[0] == "--audio") await AudioProcessor.ProcessAsync(args[1], args[2], args[3], timeout.Token, start, duration);
        else await AudioProcessor.RemoteAsync(args[1], args[2], args[3], timeout.Token, start, duration);
        return 0;
    }
    catch (Exception error) when (error is not OutOfMemoryException)
    {
        Console.Error.WriteLine("Audio processing failed.");
        return 1;
    }
}
if (args.Length == 3 && args[0] == "--remote")
{
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await RemotePackageProcessor.ProcessAsync(args[1], args[2], timeout.Token);
        return 0;
    }
    catch (Exception error) when (error is not OutOfMemoryException)
    {
        // Signed URLs are capabilities. Neither an HTTP error nor its exception may reach logs.
        Console.Error.WriteLine("Remote package processing failed.");
        return 1;
    }
}
if (args.Length == 4 && args[0] is "--media" or "--media-remote" && MediaProfileArgument(args[1]) is { } profile)
{
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        if (args[0] == "--media")
            await MediaProcessor.ProcessAsync(args[2], args[3], profile, timeout.Token);
        else
            await RemoteMediaProcessor.ProcessAsync(profile, args[2], args[3], timeout.Token);
        // A refused image is a normal result: its rejection is in the output.
        return 0;
    }
    catch (Exception error) when (error is not OutOfMemoryException)
    {
        // As above, a remote failure may carry signed URLs, so no detail is printed.
        Console.Error.WriteLine("Media processing failed.");
        return 1;
    }
}
if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: Ayrport.Processor <archive.zip> <new-output-directory>" +
        " | --remote <signed-source-get-url> <signed-output-put-url>" +
        " | --audio <mp3|wav> <source> <output-file> [clipStartSeconds clipDurationSeconds]" +
        " | --audio-remote <mp3|wav> <signed-source-get-url> <signed-output-put-url> [clipStartSeconds clipDurationSeconds]" +
        " | --media <logo|gallery|svg> <image> <new-output-directory>" +
        " | --media-remote <logo|gallery|svg> <signed-source-get-url> <signed-output-put-url>");
    return 2;
}
try
{
    // A refused package is a normal result: its rejection is in the output.
    await GamePackageProcessor.ProcessOrRejectAsync(args[0], args[1]);
    return 0;
}
catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

static MediaProfile? MediaProfileArgument(string value) => value switch
{
    "logo" => MediaProfile.Logo,
    "gallery" => MediaProfile.Gallery,
    "svg" => MediaProfile.Svg,
    _ => null
};
