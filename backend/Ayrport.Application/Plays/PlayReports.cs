using System.Text.RegularExpressions;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Plays;

/// <summary>
/// Where a script of the game failed: the kind of error and its place in the game's files. Never its text, which can
/// contain what the player typed.
/// </summary>
/// <param name="Type">The error's class, as the browser names it.</param>
/// <param name="File">The file's path in the build.</param>
/// <param name="Line">0 when the browser doesn't say.</param>
/// <param name="Column">0 when the browser doesn't say.</param>
public sealed record ScriptError(string Type, string File, int Line, int Column)
{
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "AggregateError", "CompileError", "DOMException", "EvalError", "InternalError", "LinkError", "RangeError",
        "ReferenceError", "RuntimeError", "SyntaxError", "TypeError", "URIError"
    };

    /// <summary>The browser's own classes. A game can name its classes anything, so those are all <c>Error</c>.</summary>
    public string KnownType => Known.Contains(Type) ? Type : "Error";
}

/// <summary>
/// <c>POST /api/games/{gameId}/launches/{launchId}/report</c>: what the player page can say about a play. It sends
/// the first report when the game is ready and more until the player leaves, each with the totals so far and only the
/// errors that are new. Seconds and errors are recorded only for games and stories. The answer is the same whether it counted or not, so it tells the caller nothing about launches.
/// </summary>
/// <param name="Source">How the player came to the title: one of <see cref="PlaySources"/>, or another site's host.</param>
/// <param name="Device">One of <see cref="Devices"/>.</param>
/// <param name="LoadMilliseconds">From the first request to the game's <c>Ayrport.game.ready()</c>. The first one counts.</param>
/// <param name="Seconds">How long the game was on the screen. The longest one counts.</param>
public sealed partial record ReportPlayCommand(string? Subject, Guid GameId, Guid LaunchId, string? Source,
    string? Device, int? LoadMilliseconds, int? Seconds, IReadOnlyList<ScriptError>? Errors) : IRequest<Unit>
{
    public const int MaxLoadMilliseconds = 600_000;

    /// <summary>As long as a play session can last.</summary>
    public const int MaxSeconds = 12 * 60 * 60;

    /// <summary>For one play, over all its reports.</summary>
    public const int MaxErrors = 10;

    public static IReadOnlyList<string> Devices { get; } = ["phone", "tablet", "computer"];

    [GeneratedRegex(@"\A[a-z0-9-]{1,63}(\.[a-z0-9-]{1,63}){1,4}\z")]
    public static partial Regex Host { get; }
}

/// <summary>The sources that aren't another site.</summary>
public static class PlaySources
{
    /// <summary>A list, a search or another page here.</summary>
    public const string Here = "here";
    public const string Explore = "explore";

    /// <summary>The card that a creator puts on another site.</summary>
    public const string Embed = "embed";

    /// <summary>The address itself: a message, a bookmark, or a site that doesn't say.</summary>
    public const string Link = "link";

    public static IReadOnlyList<string> All { get; } = [Here, Explore, Embed, Link];

    /// <summary>One of them, or another site's host.</summary>
    public static bool IsSource(string? source) =>
        All.Contains(source) || source is { Length: <= 100 } && ReportPlayCommand.Host.IsMatch(source);
}

public sealed class ReportPlayCommandValidator : AbstractValidator<ReportPlayCommand>
{
    public ReportPlayCommandValidator()
    {
        RuleFor(x => x.Source).Must(PlaySources.IsSource)
            .When(x => x.Source is not null).WithMessage("Source isn't one that Ayrport knows, or a host name.");
        RuleFor(x => x.Device).Must(device => ReportPlayCommand.Devices.Contains(device))
            .When(x => x.Device is not null).WithMessage("Device must be phone, tablet or computer.");
        RuleFor(x => x.LoadMilliseconds).InclusiveBetween(0, ReportPlayCommand.MaxLoadMilliseconds)
            .WithMessage("Load time must be between 0 and 600000 milliseconds.");
        RuleFor(x => x.Seconds).InclusiveBetween(0, ReportPlayCommand.MaxSeconds)
            .WithMessage("Time played must be between 0 and 43200 seconds.");
        RuleFor(x => x.Errors).Must(errors => errors!.Count <= ReportPlayCommand.MaxErrors && errors.All(error =>
                error is { Type: not null, File.Length: >= 1 and <= 240, Line: >= 0, Column: >= 0 }))
            .When(x => x.Errors is not null).WithMessage("Errors must be up to 10, each with a type and a place.");
    }
}

public sealed class ReportPlayCommandHandler(IPlayRecorder plays) : IRequestHandler<ReportPlayCommand, Unit>
{
    public async Task<Unit> Handle(ReportPlayCommand request, CancellationToken cancellationToken)
    {
        await plays.ReportAsync(request, cancellationToken);
        return Unit.Value;
    }
}
