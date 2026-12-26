using System.Security.Cryptography;
using System.Text;
using Ayrport.Application.Common;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Ayrport.Application.Players;

/// <summary>What one deletion removed. A repeated deletion answers with zeros.</summary>
public sealed record PlayerDataDeletion(int Saves, int Preferences, int Scores, int Rooms, int PlayGrants,
    int Invitations, int Launches, int PlayHistory, int ApiKeys, int Likes, int Achievements);

/// <summary>
/// What to delete for one person. <see cref="VerifiedEmail"/> finds invitations addressed to their address.
/// <see cref="AccountDeleted"/>: Accounts deleted the person, so a moderator's decision about them goes too.
/// </summary>
public sealed record PlayerDataScope(string Subject, string? VerifiedEmail, bool AccountDeleted = false);

/// <summary>
/// Deletes a person's Ayrport data in one transaction (see <see cref="DeletePlayerDataCommand"/> for what that is).
/// </summary>
public interface IPlayerDataEraser
{
    Task<PlayerDataDeletion> EraseAsync(PlayerDataScope scope, CancellationToken ct = default);
}

/// <summary>
/// <c>POST /api/me/data/delete</c>: deletes what Ayrport keeps about the signed-in person, in one transaction
///. Null when the confirmation isn't their email address or subject.
/// <list type="bullet">
/// <item>Deleted: their saves and save requests, preferences, scores, play grants, share invitations addressed to
/// them, their launches and socket tickets, and their presence and messages in game rooms (a room they created stays
/// for the others, without a creator).</item>
/// <item>Kept without them: invitations they sent (no inviter name). Opaque subjects recorded as the actor on a
/// workspace's content stay.</item>
/// </list>
/// Their account, workspaces and games stay, and so does a moderator's decision to hide them. Deleting the account in
/// Accounts removes those too (<c>AccountEraser</c>).
/// </summary>
public sealed record DeletePlayerDataCommand(string Subject, string? VerifiedEmail, string? AccountEmail,
    string? Confirmation) : IRequest<PlayerDataDeletion?>;

public sealed class DeletePlayerDataCommandValidator : AbstractValidator<DeletePlayerDataCommand>
{
    public DeletePlayerDataCommandValidator()
    {
        RuleFor(x => x.Subject).NotEmpty();
        RuleFor(x => x.Confirmation).NotEmpty().MaximumLength(PersonText.MaxEmail + PersonText.MaxSubject)
            .WithMessage("Type your email address to confirm.");
    }
}

public sealed class DeletePlayerDataCommandHandler(IPlayerDataEraser eraser,
    ILogger<DeletePlayerDataCommandHandler> logger) : IRequestHandler<DeletePlayerDataCommand, PlayerDataDeletion?>
{
    public async Task<PlayerDataDeletion?> Handle(DeletePlayerDataCommand request, CancellationToken cancellationToken)
    {
        if (!Confirms(request))
            return null;
        var deleted = await eraser.EraseAsync(new PlayerDataScope(request.Subject, request.VerifiedEmail),
            cancellationToken);
        // Logs never carry the subject: whose data it was stays out of them.
        logger.LogInformation("Deleted one person's Ayrport data");
        return deleted;
    }

    /// <summary>The confirmation is the person's email address (any case), or exactly their subject.</summary>
    private static bool Confirms(DeletePlayerDataCommand request)
    {
        var typed = request.Confirmation?.Trim() ?? "";
        return string.Equals(typed, request.Subject, StringComparison.Ordinal) ||
               request.AccountEmail is { Length: > 0 } email &&
               string.Equals(typed, email.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>A game's pseudonymous id for one player, as game services show it (scores, rooms).</summary>
public static class GamePlayerIds
{
    public static string For(Guid gameId, string subject) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(gameId.ToString("N") + ":" + subject)))[..32];
}
