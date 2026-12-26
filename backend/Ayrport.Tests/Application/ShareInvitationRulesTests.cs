using Ayrport.Application.Common;
using Ayrport.Application.Sharing;
using Jagveer.Platform.Runtime.SignIn;

namespace Ayrport.Tests.Application;

/// <summary>Secret tokens, share links, who may answer an invitation, and the text that labels people.</summary>
public sealed class ShareInvitationRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Tokens_are_random_url_safe_and_stored_only_as_a_hash()
    {
        var tokens = Enumerable.Range(0, 50).Select(_ => SecretTokens.Create("")).ToList();
        Assert.Equal(50, tokens.Distinct().Count());
        Assert.All(tokens, token => Assert.Matches("^[A-Za-z0-9_-]{43}$", token));
        var hash = SecretTokens.Hash(tokens[0]);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.DoesNotContain(tokens[0], hash);
        Assert.True(ShareInvitationTokens.Matches(tokens[0], hash));
        Assert.False(ShareInvitationTokens.Matches(tokens[1], hash));
        Assert.False(ShareInvitationTokens.Matches(null, hash));
        Assert.False(ShareInvitationTokens.Matches("", hash));
        Assert.False(ShareInvitationTokens.Matches(new string('a', 129), hash));
    }

    [Fact]
    public void The_link_carries_the_token_in_its_fragment()
    {
        var id = Guid.NewGuid();
        Assert.Equal($"https://ayrport.example.test/shares/{id}#token=abc",
            ShareInvitationTokens.Link("https://ayrport.example.test/", id, "abc"));
        var uri = new Uri(ShareInvitationTokens.Link("https://ayrport.example.test", id, "abc"));
        Assert.Equal($"/shares/{id}", uri.AbsolutePath);
        Assert.Equal("", uri.Query);
    }

    [Fact]
    public void Only_the_verified_address_with_the_link_answers_and_only_the_link_explains_a_refusal()
    {
        var token = SecretTokens.Create("");
        var invitation = new ShareInvitation(Guid.NewGuid(), Guid.NewGuid(), "ada@example.com",
            InvitationStatus.Pending, SecretTokens.Hash(token), null, "owner", null, Now, Now.AddDays(7), null);
        ShareOutcome? Refusal(string? verifiedEmail, string? given, bool required = true) =>
            ShareInvitation.RefusalFor(invitation, new CallerIdentity("someone", null, verifiedEmail), given, required);

        Assert.Null(Refusal("ada@example.com", token));
        Assert.Null(Refusal("ada@example.com", null, required: false));
        Assert.Equal(ShareOutcome.LinkRequired, Refusal("ada@example.com", null));
        Assert.Equal(ShareOutcome.NotFound, Refusal("ada@example.com", SecretTokens.Create("")));
        Assert.Equal(ShareOutcome.NotFound, Refusal("other@example.com", null));
        Assert.Equal(ShareOutcome.RecipientMismatch, Refusal("other@example.com", token));
        Assert.Equal(ShareOutcome.EmailNotVerified, Refusal(null, token));
        Assert.Equal(ShareOutcome.NotFound, ShareInvitation.RefusalFor(null, new("someone", null, null), token, true));
    }

    [Fact]
    public void A_link_ends_no_later_than_the_access_it_gives()
    {
        Assert.Equal(Now.AddDays(7), ShareInvitationTokens.End(Now, null));
        Assert.Equal(Now.AddDays(7), ShareInvitationTokens.End(Now, Now.AddDays(30)));
        Assert.Equal(Now.AddDays(1), ShareInvitationTokens.End(Now, Now.AddDays(1)));
    }

    [Fact]
    public void An_invitation_expires_only_while_it_waits()
    {
        var invitation = new ShareInvitation(Guid.NewGuid(), Guid.NewGuid(), "ada@example.com",
            InvitationStatus.Pending, new string('0', 64), null, "owner", null, Now.AddDays(-7), Now, null);

        Assert.Equal(InvitationStatus.Pending, invitation.StatusAt(Now.AddTicks(-1)));
        Assert.Equal(InvitationStatus.Expired, invitation.StatusAt(Now));
        Assert.Equal(InvitationStatus.Revoked,
            (invitation with { Status = InvitationStatus.Revoked }).StatusAt(Now.AddDays(1)));
    }

    [Fact]
    public void Names_and_addresses_from_a_token_are_trimmed_cut_and_never_unsafe()
    {
        Assert.Equal("Ada", PersonText.Label("  Ada "));
        Assert.Null(PersonText.Label("   "));
        Assert.Null(PersonText.Label("Ada\u0000Lovelace"));
        Assert.Equal(200, PersonText.Label(new string('x', 300))!.Length);
        Assert.Equal("ada@example.com", PersonText.NormalizeEmail(" Ada@Example.COM "));
        Assert.True(PersonText.IsName(" Arcade "));
        Assert.False(PersonText.IsName("tab\tname"));
        Assert.False(PersonText.IsName(new string('n', 201)));
    }
}
