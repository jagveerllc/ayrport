using Ayrport.Application.Players;
using MediatR;

namespace Ayrport.Application.WorkServices;

/// <summary>The name that the player shows to this work, or null. Nothing else about them.</summary>
public sealed record PersonView(string? Name);

public sealed record GetPersonQuery(WorkServiceCaller Caller) : IRequest<PersonView>;

public sealed class GetPersonQueryHandler(IWorkNameStore names) : IRequestHandler<GetPersonQuery, PersonView>
{
    public async Task<PersonView> Handle(GetPersonQuery request, CancellationToken cancellationToken) =>
        new((await names.FindAsync(request.Caller.WorkId, [request.Caller.Subject], viewer: null, cancellationToken))
            .GetValueOrDefault(request.Caller.Subject)?.Handle);
}
