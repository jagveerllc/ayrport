using Ayrport.Application.Access;
using Ayrport.Domain.Access;

namespace Ayrport.Tests.Access;

public sealed class WorkAccessTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private const string OwnerId = "ws_owner";
    private const string OtherId = "ws_other";
    private static readonly Guid WorkId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static PublishingEntitlement Active => new(OwnerId, true, Now.AddHours(1));
    private static WorkSnapshot Work(WorkAudience audience, bool published = true) =>
        new(WorkId, OwnerId, audience, published, true, false);
    private static WorkspaceMembership Member(string subject, WorkspaceRole role = WorkspaceRole.Member) =>
        new(OwnerId, subject, role);
    private static PlayerContext Player(string? subject = null, WorkspaceMembership? membership = null,
        PersonPlayGrant? grant = null, bool seesMaker = true) => new(subject, membership, grant, seesMaker);

    [Fact]
    public void Pro_member_cannot_publish_into_an_unrelated_free_team()
    {
        var unrelatedPro = new PublishingEntitlement(OtherId, true, Now.AddHours(1));
        Assert.Equal(AccessDecision.PublisherOffline,
            WorkAccess.CanPublish(OwnerId, "alice", Member("alice"), unrelatedPro, Now));
        Assert.Equal(AccessDecision.NotFound,
            WorkAccess.CanPublish(OwnerId, "alice", new(OtherId, "alice", WorkspaceRole.Owner), Active, Now));
        Assert.Equal(AccessDecision.NotFound,
            WorkAccess.CanPublish(OwnerId, "mallory", Member("alice"), Active, Now));
    }

    [Fact]
    public void Team_viewer_can_play_but_cannot_publish_or_preview_draft()
    {
        var viewer = Member("viewer", WorkspaceRole.Viewer);
        Assert.Equal(AccessDecision.Forbidden, WorkAccess.CanPublish(OwnerId, "viewer", viewer, Active, Now));
        Assert.Equal(AccessDecision.Allowed,
            WorkAccess.CanPlay(Work(WorkAudience.Team), Active, Player("viewer", viewer), Now));
        Assert.Equal(AccessDecision.NotFound,
            WorkAccess.CanPlay(Work(WorkAudience.Team, published: false), Active,
                Player("viewer", viewer), Now, preview: true));
    }

    [Fact]
    public void Free_player_with_a_person_grant_can_play_but_cannot_edit()
    {
        var recipient = Player("free-player", grant: new(WorkId, "free-player"));
        Assert.Equal(AccessDecision.Allowed,
            WorkAccess.CanPlay(Work(WorkAudience.People), Active, recipient, Now));
        Assert.Equal(AccessDecision.NotFound,
            WorkAccess.CanPlay(Work(WorkAudience.People), Active,
                Player("other", grant: new(WorkId, "free-player")), Now));
        Assert.Equal(AccessDecision.NotFound, WorkAccess.CanPublish(OwnerId, "free-player", null, Active, Now));
    }

    [Theory]
    [InlineData(WorkAudience.Public)]
    [InlineData(WorkAudience.Unlisted)]
    public void Open_play_needs_explicit_publication_a_validated_release_and_a_maker_the_player_sees(
        WorkAudience audience)
    {
        var work = Work(audience);
        Assert.Equal(AccessDecision.NotFound, WorkAccess.CanPlay(work, Active, Player(seesMaker: false), Now));
        Assert.Equal(AccessDecision.NotFound, WorkAccess.CanPlay(work with { IsPublished = false }, Active, Player(), Now));
        Assert.Equal(AccessDecision.NotFound, WorkAccess.CanPlay(work with { HasValidatedRelease = false }, Active, Player(), Now));
        Assert.Equal(AccessDecision.Allowed, WorkAccess.CanPlay(work, Active, Player(), Now));
    }

    [Fact]
    public void Paid_period_boundary_stops_every_audience_immediately()
    {
        var until = Now.AddSeconds(1);
        var entitlement = new PublishingEntitlement(OwnerId, true, until);
        var shared = Player("friend", grant: new(WorkId, "friend"));
        Assert.Equal(AccessDecision.Allowed,
            WorkAccess.CanPlay(Work(WorkAudience.People), entitlement, shared, Now));
        Assert.Equal(AccessDecision.PublisherOffline,
            WorkAccess.CanPlay(Work(WorkAudience.People), entitlement, shared, until));
        Assert.Equal(AccessDecision.PublisherOffline,
            WorkAccess.CanPlay(Work(WorkAudience.Public), entitlement, Player(), until));
        Assert.Equal(AccessDecision.PublisherOffline,
            WorkAccess.CanPublish(OwnerId, "creator", Member("creator"), entitlement, until));
    }

    [Fact]
    public void Revocation_and_moderation_override_player_access()
    {
        var expiredGrant = new PersonPlayGrant(WorkId, "friend", Now);
        Assert.Equal(AccessDecision.NotFound,
            WorkAccess.CanPlay(Work(WorkAudience.People), Active,
                Player("friend", grant: expiredGrant), Now));
        Assert.Equal(AccessDecision.PublisherOffline,
            WorkAccess.CanPlay(Work(WorkAudience.Public), Active with { Suspended = true },
                Player(), Now));
        Assert.Equal(AccessDecision.NotFound,
            WorkAccess.CanPlay(Work(WorkAudience.Public) with { IsHidden = true },
                Active, Player(), Now));
    }
}
