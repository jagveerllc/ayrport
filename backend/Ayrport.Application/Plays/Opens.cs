using Ayrport.Application.Works;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Plays;

/// <summary>
/// <c>POST /api/works/{gameId}/opens</c>: somebody has a published poem or graphic open, or plays a track. The page says so
/// once each time, after a few seconds or when the sound starts, and it counts like a play of a game. Previews don't
/// count, nor does what a paid title shows before it is bought. The answer is the same whether it counted or not.
/// </summary>
/// <param name="Source">How the reader came to the title: one of <see cref="PlaySources"/>, or another site's host.</param>
/// <param name="Device">One of <see cref="ReportPlayCommand.Devices"/>.</param>
public sealed record CountOpenCommand(string? Subject, Guid GameId, string? Source, string? Device) : IRequest<Unit>;

public sealed class CountOpenCommandValidator : AbstractValidator<CountOpenCommand>
{
    public CountOpenCommandValidator()
    {
        RuleFor(x => x.Source).Must(PlaySources.IsSource)
            .When(x => x.Source is not null).WithMessage("Source isn't one that Ayrport knows, or a host name.");
        RuleFor(x => x.Device).Must(device => ReportPlayCommand.Devices.Contains(device))
            .When(x => x.Device is not null).WithMessage("Device must be phone, tablet or computer.");
    }
}

public sealed class CountOpenCommandHandler(WorkReader reader, IPlayRecorder plays, TimeProvider clock)
    : IRequestHandler<CountOpenCommand, Unit>
{
    public async Task<Unit> Handle(CountOpenCommand request, CancellationToken cancellationToken)
    {
        var read = await reader.OpenAsync(new WorkRequest(request.Subject, request.GameId, Preview: false, ReleaseId: null),
            cancellationToken);
        if (read.Value is { Locked: false } work)
            await plays.RecordAsync(new StartedPlay(Guid.NewGuid(), request.GameId, work.ReleaseId, request.Subject, clock.GetUtcNow())
            {
                Source = request.Source, Device = request.Device, Recent = false
            }, cancellationToken);
        return Unit.Value;
    }
}
