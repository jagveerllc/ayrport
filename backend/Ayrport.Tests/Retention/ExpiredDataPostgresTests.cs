using System.Net;
using System.Runtime.CompilerServices;
using Ayrport.Api.Storage;
using Ayrport.Application.Players;
using Ayrport.Application.Sharing;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ayrport.Tests.Retention;

/// <summary>Rows kept only for a while are removed kind by kind, and an export that breaks is never half a file.</summary>
public sealed class ExpiredDataPostgresTests
{
    [PostgresFact]
    public async Task WithdrawnCommentLimitsExpireWithoutAnotherPost()
    {
        await using var api = await RetentionApi.StartAsync();
        var now = api.Clock.GetUtcNow();
        await api.DbAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "WithdrawnPostLimits" ("RateKey", "CreatedAt")
            VALUES ('expired', {now.AddMinutes(-1)}), ('current', {now.AddSeconds(-59)})
            """));

        Assert.Empty(await SweepAsync(api));
        Assert.Equal(["current"], await api.DbAsync(db => db.Database.SqlQueryRaw<string>(
            """SELECT "RateKey" AS "Value" FROM "WithdrawnPostLimits" """).ToListAsync()));
    }

    [PostgresFact]
    public async Task One_kind_that_cannot_be_removed_never_keeps_the_others()
    {
        await using var api = await RetentionApi.StartAsync();
        var now = api.Clock.GetUtcNow();
        var (work, release) = await api.WorkAsync();
        WorkPlayRecord Play(string source, DateTimeOffset at) => new()
        {
            LaunchId = Guid.NewGuid(), WorkId = work, ReleaseId = release, Day = DateOnly.FromDateTime(at.UtcDateTime), Source = source
        };
        await api.DbAsync(async db =>
        {
            db.WorkPlays.AddRange(Play("old", now.AddYears(-1)), Play("current", now));
            foreach (var days in new[] { 179, 181 })
                db.SeenCards.Add(new SeenCardRecord
                {
                    Subject = $"{days}", CardId = work, WorkId = work, SeenAt = now.AddDays(-days)
                });
            foreach (var days in new[] { 0, 1, 2 })
                db.AiCallDays.Add(new AiCallDay { WorkspaceId = $"{days}", Day = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-days), Calls = 1 });
            await db.SaveChangesAsync();
            // An early step now fails on every pass.
            await db.Database.ExecuteSqlRawAsync("""DROP TABLE "WorkRooms" CASCADE""");
        });

        Assert.Equal(["rooms"], await SweepAsync(api));

        Assert.Equal(["current"], await api.DbAsync(db => db.WorkPlays.Select(p => p.Source).ToListAsync()));
        Assert.Equal(["179"], await api.DbAsync(db => db.SeenCards.Select(c => c.Subject).ToListAsync()));
        Assert.Equal(["0", "1"], await api.DbAsync(db => db.AiCallDays.Select(d => d.WorkspaceId).Order().ToListAsync()));
    }

    [PostgresFact]
    public async Task An_address_goes_a_month_after_its_invitation_or_share_ended_and_stays_with_a_share_that_gives_access()
    {
        await using var api = await RetentionApi.StartAsync();
        var now = api.Clock.GetUtcNow();
        var (work, _) = await api.WorkAsync();
        var (recent, old) = (now.AddDays(-29), now.AddDays(-31));
        WorkShareInvitationRecord Invitation(string name, InvitationStatus status, DateTimeOffset expiresAt,
            DateTimeOffset? respondedAt = null, DateTimeOffset? askedAt = null) => new()
        {
            Id = Guid.NewGuid(), WorkId = work, Email = name + "@example.com", Status = status, TokenHash = name,
            InvitedBySubject = RetentionApi.Owner, CreatedAt = expiresAt.AddDays(-7), ExpiresAt = expiresAt, AskedAt = askedAt,
            RespondedAt = respondedAt,
            RespondedBySubject = status is InvitationStatus.Accepted or InvitationStatus.Declined ? name : null
        };
        WorkPlayGrantRecord Share(string name, DateTimeOffset? expiresAt, string? email = null) => new()
        {
            Id = Guid.NewGuid(), WorkId = work, Subject = name, Email = (email ?? name) + "@example.com", ExpiresAt = expiresAt
        };
        await api.DbAsync(async db =>
        {
            db.WorkPlayGrants.AddRange(Share("plays", null), Share("plays-a-while", now.AddDays(1)), Share("ended", recent),
                Share("ended-long-ago", old), Share("moved", null, "moved-to"));
            db.WorkShareInvitations.AddRange(
                Invitation("open", InvitationStatus.Pending, now.AddDays(1)),
                Invitation("expired", InvitationStatus.Pending, recent),
                Invitation("expired-long-ago", InvitationStatus.Pending, old),
                Invitation("asks", InvitationStatus.Pending, old, askedAt: recent),
                Invitation("asked-long-ago", InvitationStatus.Pending, old.AddDays(-9), askedAt: old),
                Invitation("replaced", InvitationStatus.Expired, old, respondedAt: recent),
                Invitation("declined", InvitationStatus.Declined, old, respondedAt: recent),
                Invitation("declined-long-ago", InvitationStatus.Declined, old, respondedAt: old),
                Invitation("withdrawn", InvitationStatus.Revoked, old, respondedAt: recent),
                Invitation("withdrawn-long-ago", InvitationStatus.Revoked, old, respondedAt: old),
                Invitation("plays", InvitationStatus.Accepted, old, respondedAt: old),
                Invitation("plays-a-while", InvitationStatus.Accepted, old, respondedAt: old),
                Invitation("ended", InvitationStatus.Accepted, old, respondedAt: old),
                // The share is gone, or has the newer address of the same person.
                Invitation("removed", InvitationStatus.Accepted, old, respondedAt: old),
                Invitation("moved", InvitationStatus.Accepted, old, respondedAt: old));
            await db.SaveChangesAsync();
        });

        Assert.Empty(await SweepAsync(api));

        Assert.Equal(["ended", "moved-to", "plays", "plays-a-while"],
            Names(await api.DbAsync(db => db.WorkPlayGrants.Select(g => g.Email).ToListAsync())));
        Assert.Equal(["asks", "declined", "expired", "open", "plays", "plays-a-while", "withdrawn"],
            Names(await api.DbAsync(db => db.WorkShareInvitations.Select(i => i.Email).ToListAsync())));

        static string[] Names(List<string> addresses) =>
            addresses.Select(a => a[..a.IndexOf('@')]).Order(StringComparer.Ordinal).ToArray();
    }

    private static async Task<IReadOnlyList<string>> SweepAsync(RetentionApi api)
    {
        using var worker = new ExpiredDataWorker(api.Services.GetRequiredService<IServiceScopeFactory>(), api.Clock,
            NullLogger<ExpiredDataWorker>.Instance);
        return await worker.SweepAsync(CancellationToken.None);
    }

    [PostgresFact]
    public async Task An_export_that_breaks_half_way_fails_and_one_that_cannot_start_answers_a_problem()
    {
        var saves = new BreakingSaves();
        await using var api = await RetentionApi.StartAsync(services: services =>
            services.AddSingleton<IPlayerSaveStore>(saves));

        saves.Readable = 0;
        Assert.Equal(HttpStatusCode.InternalServerError,
            (await api.GetAsync("/api/me/saves/export", RetentionApi.Member)).StatusCode);

        // The first save has been sent when the second can't be read: the download fails instead of ending early.
        saves.Readable = 1;
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var response = await api.GetAsync("/api/me/saves/export", RetentionApi.Member);
            await response.Content.ReadAsStringAsync();
        });
    }

    private sealed class BreakingSaves : IPlayerSaveStore
    {
        public int Readable { get; set; }

        public async IAsyncEnumerable<SaveExportItem> ExportAsync(string subject, Guid? workId,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            for (var slot = 0; slot < Readable; slot++)
                yield return new SaveExportItem(Guid.NewGuid(), "A game", "slot-" + slot, Guid.NewGuid(),
                    DateTimeOffset.UnixEpoch, "{}");
            await Task.Yield();
            throw new InvalidOperationException("The database went away.");
        }

        public Task<int> DeleteAsync(string subject, Guid? workId, CancellationToken ct = default) =>
            Task.FromResult(0);
    }
}
