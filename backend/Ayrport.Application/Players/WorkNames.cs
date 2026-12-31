using Ayrport.Application.Access;
using FluentValidation;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;

namespace Ayrport.Application.Players;

/// <summary>
/// Whether a player shows who they are in a title: to the work itself (<c>person.get</c>, <c>scores.top</c>) and next to their scores
/// on its page. Nobody is shown who didn't say yes, and a yes for one title is none for the next (MSG-21).
/// </summary>
public interface IWorkNameStore
{
    /// <summary>What the player chose for the title. Null while they were never asked.</summary>
    Task<bool?> FindChoiceAsync(Guid workId, string subject, CancellationToken ct = default);

    Task SetAsync(Guid workId, string subject, bool shown, CancellationToken ct = default);

    /// <summary>Takes every yes of the player back.</summary>
    Task HideAllAsync(string subject, CancellationToken ct = default);

    /// <summary>Those of these players who show their name in the title, by subject, as far as the viewer (null: a visitor) sees them.</summary>
    Task<IReadOnlyDictionary<string, ProfileSummary>> FindAsync(Guid workId, IReadOnlyCollection<string> subjects, string? viewer,
        CancellationToken ct = default);
}

public sealed record WorkNameView(bool Shown);

/// <summary><c>PUT /api/works/{workId}/name</c>. Showing it needs a handle. Null for a title that they can't open.</summary>
public sealed record SetWorkNameCommand(string Subject, Guid WorkId, bool? Shown) : IRequest<WorkNameView?>;

public sealed class SetWorkNameCommandValidator : AbstractValidator<SetWorkNameCommand>
{
    public SetWorkNameCommandValidator() => RuleFor(x => x.Shown).NotNull();
}

/// <summary><c>DELETE /api/me/names</c>: no title gets the person's name any more.</summary>
public sealed record HideMyNameCommand(string Subject) : IRequest;

public sealed class WorkNameHandlers(IWorkNameStore names, WorkReadService access, IMakers people)
    : IRequestHandler<SetWorkNameCommand, WorkNameView?>, IRequestHandler<HideMyNameCommand>
{
    public async Task<WorkNameView?> Handle(SetWorkNameCommand request, CancellationToken cancellationToken)
    {
        if ((await access.ReadAsync(request.WorkId, request.Subject, cancellationToken: cancellationToken)).Work is null) return null;
        if (request.Shown!.Value) await people.RequirePublicPersonAsync(request.Subject, cancellationToken);
        await names.SetAsync(request.WorkId, request.Subject, request.Shown.Value, cancellationToken);
        return new(request.Shown.Value);
    }

    public Task Handle(HideMyNameCommand request, CancellationToken cancellationToken) =>
        names.HideAllAsync(request.Subject, cancellationToken);
}
