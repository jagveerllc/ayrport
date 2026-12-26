using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Infrastructure.Works;
using Jagveer.Platform.Runtime.Profiles;

namespace Ayrport.Infrastructure.Accounts;

/// <summary>
/// Who has a page in this app: whoever published a title for everyone, commented on one, shares a public collection, or
/// shows their name next to a score. An unlisted title gives nobody a page: only who has its address knows of it.
/// </summary>
public sealed class PublicPeople(AyrportDbContext db) : IPublicProfiles
{
    public IQueryable<string> Ids => Titles.Select(g => g.WorkspaceId).Concat(db.Set<Profile>().Where(p => p.Sub != null && (
            db.Set<GameComment>().Any(c => c.AuthorSubject == p.Sub && c.State == "visible" && c.HiddenAt == null &&
                Titles.Any(g => g.Id == c.GameId)) ||
            db.Set<ExhibitionRecord>().Any(c => c.Owner == p.Sub && c.Visibility == CollectionVisibility.Public &&
                c.HiddenAt == null) ||
            db.NamedPlayers.Any(n => n.Subject == p.Sub) &&
                db.GameScores.Any(s => s.Subject == p.Sub && !s.Preview && Titles.Any(g => g.Id == s.GameId))))
        .Select(p => p.Id));

    /// <summary>
    /// Accounts knows who is in a Team, and is asked on every check. Here a Team's members see it like everyone else.
    /// </summary>
    public IQueryable<TeamMember> Members => db.Set<Profile>().Where(p => false)
        .Select(p => new TeamMember { ProfileId = p.Id, TeamId = p.Id });

    private IQueryable<GameRecord> Titles => db.Games.Where(g => g.IsPublished && g.Audience == GameAudience.Public &&
        g.HiddenAt == null && g.RetiredAt == null);
}
