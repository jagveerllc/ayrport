using Ayrport.Application.Access;
using FluentValidation;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;

namespace Ayrport.Application.Players;

/// <summary>
/// Whether a player shows who they are next to their scores: off until they turn it on, and one choice for every work. Then
/// works see their handle (<c>getPlayer</c>, <c>leaderboard</c>) and a work's page their profile. Otherwise they are
/// anonymous there.
/// </summary>
/// <param name="Name">The handle that others see. Null when they see none.</param>
public sealed record PlayerNameView(bool Shown, string? Name);

public interface IPlayerNameStore
{
    Task<bool> IsShownAsync(string subject, CancellationToken ct = default);

    Task SetAsync(string subject, bool shown, CancellationToken ct = default);

    /// <summary>Those of these players who show their name, by subject, as far as the viewer (null: a visitor) sees them.</summary>
    Task<IReadOnlyDictionary<string, ProfileSummary>> FindAsync(IReadOnlyCollection<string> subjects, string? viewer,
        CancellationToken ct = default);
}

public static class PlayerNames
{
    /// <summary>The name that others see for one player.</summary>
    public static async Task<string?> FindAsync(this IPlayerNameStore names, string subject, CancellationToken ct) =>
        (await names.FindAsync([subject], viewer: null, ct)).GetValueOrDefault(subject)?.Handle;
}

/// <summary><c>GET /api/me/player-name</c>.</summary>
public sealed record GetMyPlayerNameQuery(string Subject) : IRequest<PlayerNameView>;

/// <summary><c>PUT /api/me/player-name</c>. Showing it needs a handle.</summary>
public sealed record SetMyPlayerNameCommand(string Subject, bool? Shown) : IRequest<PlayerNameView>;

public sealed class SetMyPlayerNameCommandValidator : AbstractValidator<SetMyPlayerNameCommand>
{
    public SetMyPlayerNameCommandValidator()
    {
        RuleFor(x => x.Shown).NotNull();
    }
}

public sealed class MyPlayerNameHandlers(IPlayerNameStore names, IMakers people)
    : IRequestHandler<GetMyPlayerNameQuery, PlayerNameView>, IRequestHandler<SetMyPlayerNameCommand, PlayerNameView>
{
    public async Task<PlayerNameView> Handle(GetMyPlayerNameQuery request, CancellationToken cancellationToken) =>
        await names.IsShownAsync(request.Subject, cancellationToken)
            ? new(true, await names.FindAsync(request.Subject, cancellationToken))
            : new(false, null);

    public async Task<PlayerNameView> Handle(SetMyPlayerNameCommand request, CancellationToken cancellationToken)
    {
        if (request.Shown!.Value) await people.RequirePublicPersonAsync(request.Subject, cancellationToken);
        await names.SetAsync(request.Subject, request.Shown.Value, cancellationToken);
        return await Handle(new GetMyPlayerNameQuery(request.Subject), cancellationToken);
    }
}
