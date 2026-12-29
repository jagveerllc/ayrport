using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Jams;
using MediatR;

namespace Ayrport.Api.Endpoints;

/// <summary>Game jams: operators run them, editors enter games, and signed-in people vote.</summary>
public static class JamEndpoints
{
    private sealed record JamBody(string? Title, string? Theme, string? Description, DateTimeOffset? StartsAt,
        DateTimeOffset? EndsAt, DateTimeOffset? VotingEndsAt);

    public static void Map(WebApplication app)
    {
        var jams = app.MapGroup("/api/jams").LimitCatalog();
        jams.MapGet("", async (HttpContext http, ISender sender, CancellationToken ct) =>
            Results.Ok(await sender.Send(new ListJamsQuery(http.User.Subject()), ct)));
        jams.MapGet("/{id:guid}", async (Guid id, HttpContext http, ISender sender, CancellationToken ct) =>
            await sender.Send(new GetJamQuery(http.User.Subject(), id), ct) is { } jam ? Results.Ok(jam) : ApiProblems.NotFound());

        if (!app.Services.GetRequiredService<Ayrport.Application.Access.AdministrationOptions>().JamsEnabled)
        {
            jams.MapPost("", async (JamBody body, HttpContext http, ISender sender, CancellationToken ct) =>
                await sender.Send(Save(http, null, body), ct) is { } jam
                    ? Results.Created($"/api/jams/{jam.Id}", jam) : ApiProblems.NotFound()).RequireAuthorization().LimitEdits();
            jams.MapPut("/{id:guid}", async (Guid id, JamBody body, HttpContext http, ISender sender, CancellationToken ct) =>
                await sender.Send(Save(http, id, body), ct) is { } jam ? Results.Ok(jam) : ApiProblems.NotFound())
                .RequireAuthorization().LimitEdits();
            jams.MapDelete("/{id:guid}", async (Guid id, HttpContext http, ISender sender, CancellationToken ct) =>
                await sender.Send(new DeleteJamCommand(http.User.Subject(), id), ct) ? Results.NoContent() : ApiProblems.NotFound())
                .RequireAuthorization().LimitEdits();
        }

        jams.MapPut("/{id:guid}/entries/{gameId:guid}", async (Guid id, Guid gameId, HttpContext http, ISender sender,
            CancellationToken ct) => Answer(await sender.Send(new EnterJamCommand(http.User.Subject(), id, gameId), ct)))
            .RequireAuthorization().LimitEdits();
        jams.MapDelete("/{id:guid}/entries/{gameId:guid}", async (Guid id, Guid gameId, HttpContext http, ISender sender,
            CancellationToken ct) => Answer(await sender.Send(new LeaveJamCommand(http.User.Subject(), id, gameId), ct)))
            .RequireAuthorization().LimitEdits();

        app.MapPut("/api/jams/{id:guid}/votes/{gameId:guid}", (Guid id, Guid gameId, HttpContext http, ISender sender,
            CancellationToken ct) => VoteAsync(id, gameId, true, http, sender, ct)).RequireAuthorization().LimitLikes();
        app.MapDelete("/api/jams/{id:guid}/votes/{gameId:guid}", (Guid id, Guid gameId, HttpContext http, ISender sender,
            CancellationToken ct) => VoteAsync(id, gameId, false, http, sender, ct)).RequireAuthorization().LimitLikes();
    }

    private static SaveJamCommand Save(HttpContext http, Guid? id, JamBody body) => new(http.User.Subject(), id, body.Title,
        body.Theme, body.Description, body.StartsAt, body.EndsAt, body.VotingEndsAt);

    private static async Task<IResult> VoteAsync(Guid id, Guid gameId, bool vote, HttpContext http, ISender sender,
        CancellationToken ct) => http.User.Subject() is { } subject
            ? Answer(await sender.Send(new VoteInJamCommand(subject, id, gameId, vote), ct))
            : ApiProblems.SignInRequired();

    private static IResult Answer(JamOutcome outcome) => outcome switch
    {
        JamOutcome.Done => Results.NoContent(),
        JamOutcome.WrongPhase => ApiProblems.Problem(409, "jam-phase",
            "This jam doesn't take that now. Its dates are on its page."),
        JamOutcome.NotEnterable => ApiProblems.Problem(409, "not-enterable",
            "Only a game that is public, and that was added after the jam started, can enter it."),
        JamOutcome.Full => ApiProblems.Problem(409, "jam-full", $"This jam has {Jam.MaxEntries} entries, which is the most it takes."),
        JamOutcome.OwnEntry => ApiProblems.Problem(409, "own-entry", "You can't vote for a game of your own workspace."),
        JamOutcome.NoVotesLeft => ApiProblems.Problem(409, "no-votes-left",
            $"You gave your {Jam.MaxVotes} votes. Take one back to vote for another game."),
        _ => ApiProblems.NotFound()
    };
}
