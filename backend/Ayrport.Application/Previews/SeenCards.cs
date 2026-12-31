using MediatR;

namespace Ayrport.Application.Previews;

/// <summary>
/// The cards that a person has seen in Explore. The web app adds to it only for someone who hides those, and a card leaves it after
/// <see cref="KeptDays"/> days.
/// </summary>
public interface ISeenCards
{
    public const int KeptDays = 180;

    /// <summary>Does nothing for a card that isn't there.</summary>
    Task AddAsync(string subject, Guid cardId, DateTimeOffset at, CancellationToken ct);

    Task ClearAsync(string subject, CancellationToken ct);
}

/// <summary><c>PUT /api/explore/seen/{cardId}</c>: a challenge or scene by its own id, a poem, graphic or track by the title's.</summary>
public sealed record MarkCardSeenCommand(string Subject, Guid CardId) : IRequest;

/// <summary><c>DELETE /api/explore/seen</c>: the feed starts over.</summary>
public sealed record ForgetSeenCardsCommand(string Subject) : IRequest;

public sealed class SeenCardsHandler(ISeenCards cards, TimeProvider clock)
    : IRequestHandler<MarkCardSeenCommand>, IRequestHandler<ForgetSeenCardsCommand>
{
    public Task Handle(MarkCardSeenCommand request, CancellationToken ct) =>
        cards.AddAsync(request.Subject, request.CardId, clock.GetUtcNow(), ct);

    public Task Handle(ForgetSeenCardsCommand request, CancellationToken ct) => cards.ClearAsync(request.Subject, ct);
}
