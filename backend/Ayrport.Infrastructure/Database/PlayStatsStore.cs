using System.Security.Cryptography;
using System.Text;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Ayrport.Application.Plays;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;

namespace Ayrport.Infrastructure.Database;

public sealed class PlayStatsStore(AyrportDbContext db, ILogger<PlayStatsStore> logger)
    : IPlayRecorder, IPlayStatsStore
{
    /// <summary>The key a signed-in player is counted by in a game's days: never their subject itself.</summary>
    public static string SubjectHash(string subject) => SecretTokens.Hash(subject);

    public async Task RecordAsync(StartedPlay play, CancellationToken ct = default)
    {
        var (launchId, gameId, releaseId, subject, at) = play;
        var (source, device) = (play.Source, play.Device);
        var day = DateOnly.FromDateTime(at.UtcDateTime);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "GamePlays" ("LaunchId", "GameId", "ReleaseId", "Day", "Source", "Device", "Errors")
                VALUES ({launchId}, {gameId}, {releaseId}, {day}, {source}, {device}, 0)
                """, ct);
            if (subject is null)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "GamePlayDays" ("GameId", "Day", "Plays", "SignedInPlays", "Players")
                    VALUES ({gameId}, {day}, 1, 0, 0)
                    ON CONFLICT ("GameId", "Day") DO UPDATE SET "Plays" = "GamePlayDays"."Plays" + 1
                    """, ct);
                return;
            }
            var hash = SubjectHash(subject);
            // One statement: the player's row for the day is new only on their first play that day, and only then
            // does the day's player count go up.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH player AS (
                    INSERT INTO "GameDayPlayers" ("GameId", "Day", "SubjectHash") VALUES ({gameId}, {day}, {hash})
                    ON CONFLICT DO NOTHING
                    RETURNING 1
                )
                INSERT INTO "GamePlayDays" ("GameId", "Day", "Plays", "SignedInPlays", "Players")
                VALUES ({gameId}, {day}, 1, 1, (SELECT count(*) FROM player)::integer)
                ON CONFLICT ("GameId", "Day") DO UPDATE SET
                    "Plays" = "GamePlayDays"."Plays" + 1,
                    "SignedInPlays" = "GamePlayDays"."SignedInPlays" + 1,
                    "Players" = "GamePlayDays"."Players" + EXCLUDED."Players"
                """, ct);
            if (!play.Recent) return;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "PlayerRecentGames" ("Subject", "GameId", "LastPlayedAt", "Plays")
                VALUES ({subject}, {gameId}, {at}, 1)
                ON CONFLICT ("Subject", "GameId") DO UPDATE SET
                    "LastPlayedAt" = GREATEST("PlayerRecentGames"."LastPlayedAt", EXCLUDED."LastPlayedAt"),
                    "Plays" = "PlayerRecentGames"."Plays" + 1
                """, ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A play is never refused for its statistics (the game may also have been deleted meanwhile).
            logger.LogWarning(error, "Could not record a play of game {GameId}", gameId);
        }
    }

    public async Task ReportAsync(ReportPlayCommand report, CancellationToken ct = default)
    {
        // The launch knows whose play it is, and goes when its session has ended.
        var plays = db.GamePlays.Where(p => p.LaunchId == report.LaunchId && p.GameId == report.GameId &&
            db.GameLaunches.Any(l => l.Id == p.LaunchId && (l.Subject == null || l.Subject == report.Subject)));
        var release = await plays.Join(db.GameReleases, p => p.ReleaseId, r => r.Id, (_, r) => r.ArtifactJson).SingleOrDefaultAsync(ct);
        if (!ArtifactProfile.IsGameOrStory(release)) report = report with { Seconds = null, Errors = null };
        var counted = await plays.ExecuteUpdateAsync(set => set
            .SetProperty(p => p.Source, p => p.Source ?? report.Source)
            .SetProperty(p => p.Device, p => p.Device ?? report.Device)
            .SetProperty(p => p.LoadMilliseconds, p => p.LoadMilliseconds ?? report.LoadMilliseconds)
            .SetProperty(p => p.Seconds, p => report.Seconds > (p.Seconds ?? -1) ? report.Seconds : p.Seconds), ct);
        if (counted == 0) return;
        foreach (var error in report.Errors ?? [])
            // Only files of the build count, and only so many errors of one play.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH play AS (
                    UPDATE "GamePlays" p SET "Errors" = p."Errors" + 1
                    WHERE p."LaunchId" = {report.LaunchId} AND p."Errors" < {ReportPlayCommand.MaxErrors} AND EXISTS (
                        SELECT 1 FROM "ReleaseFiles" f WHERE f."ReleaseId" = p."ReleaseId" AND f."Path" = {error.File})
                    RETURNING p."GameId", p."ReleaseId", p."Day"
                )
                INSERT INTO "GameErrors" ("GameId", "ReleaseId", "Day", "Type", "File", "Line", "Column", "Plays")
                SELECT "GameId", "ReleaseId", "Day", {error.KnownType}, {error.File}, {error.Line}, {error.Column}, 1
                FROM play
                ON CONFLICT ("GameId", "Day", "ReleaseId", "File", "Line", "Column", "Type")
                    DO UPDATE SET "Plays" = "GameErrors"."Plays" + 1
                """, ct);
    }

    /// <summary>The plays that share a build, a source or a device, or all of the window (<see cref="Of"/>).</summary>
    private sealed record PlayGroup(int Of, Guid? ReleaseId, string? Source, string? Device, int Plays, int Loads,
        double? LoadMedian, double? LoadSlowest, int Times, double? TimeMedian, long? TimeTotal, int WithErrors)
    {
        public const int All = 0b111, Release = 0b011, Sources = 0b101, Devices = 0b110;

        public int? MedianLoad => Whole(LoadMedian);
        public int? MedianTime => Whole(TimeMedian);

        public static int? Whole(double? value) => value is { } number ? (int)Math.Round(number) : null;
    }

    public async Task<GamePlayFacts> GetAsync(Guid gameId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var days = await db.GamePlayDays.AsNoTracking()
            .Where(d => d.GameId == gameId && d.Day >= from && d.Day <= to)
            .OrderBy(d => d.Day)
            .Select(d => new PlayDay(d.Day, d.Plays, d.SignedInPlays, d.Players))
            .ToListAsync(ct);
        var players = db.GameDayPlayers.AsNoTracking()
            .Where(p => p.GameId == gameId && p.Day >= from && p.Day <= to)
            .GroupBy(p => p.SubjectHash);
        var allTime = await db.GamePlayDays.AsNoTracking().Where(d => d.GameId == gameId)
            .SumAsync(d => (long)d.Plays, ct);
        var groups = await db.Database.SqlQuery<PlayGroup>($"""
            SELECT GROUPING("ReleaseId", "Source", "Device") AS "Of", "ReleaseId", "Source", "Device",
                count(*)::int AS "Plays",
                count("LoadMilliseconds")::int AS "Loads",
                percentile_cont(0.5) WITHIN GROUP (ORDER BY "LoadMilliseconds") AS "LoadMedian",
                percentile_cont(0.9) WITHIN GROUP (ORDER BY "LoadMilliseconds") AS "LoadSlowest",
                count("Seconds")::int AS "Times",
                percentile_cont(0.5) WITHIN GROUP (ORDER BY "Seconds") AS "TimeMedian",
                sum("Seconds")::bigint AS "TimeTotal",
                (count(*) FILTER (WHERE "Errors" > 0))::int AS "WithErrors"
            FROM "GamePlays"
            WHERE "GameId" = {gameId} AND "Day" BETWEEN {from} AND {to}
            GROUP BY GROUPING SETS ((), ("ReleaseId"), ("Source"), ("Device"))
            """).ToListAsync(ct);
        var all = groups.Single(g => g.Of == PlayGroup.All);
        var builds = groups.Where(g => g.Of == PlayGroup.Release).ToDictionary(g => g.ReleaseId!.Value);
        var releases = await db.GameReleases.AsNoTracking().Where(r => builds.Keys.Contains(r.Id))
            .Select(r => new { r.Id, r.Version, r.CreatedAt }).ToDictionaryAsync(r => r.Id, ct);
        var errors = await db.GameErrors.AsNoTracking()
            .Where(e => e.GameId == gameId && e.Day >= from && e.Day <= to)
            .GroupBy(e => new { e.ReleaseId, e.Type, e.File, e.Line, e.Column })
            .Select(g => new { g.Key, Plays = g.Sum(e => e.Plays), LastDay = g.Max(e => e.Day) })
            .OrderByDescending(e => e.Plays).ThenByDescending(e => e.LastDay).ThenBy(e => e.Key.File)
            .ThenBy(e => e.Key.Line).Take(PlayStats.MaxRows)
            .ToListAsync(ct);
        return new GamePlayFacts(days, await players.CountAsync(ct), await players.CountAsync(p => p.Count() > 1, ct),
            allTime,
            all.Loads == 0 ? null : new(all.Loads, all.MedianLoad!.Value, PlayGroup.Whole(all.LoadSlowest)!.Value),
            all.Times == 0 ? null : new(all.Times, all.MedianTime!.Value, all.TimeTotal!.Value),
            Shares(PlayGroup.Sources, g => g.Source), Shares(PlayGroup.Devices, g => g.Device),
            [.. builds.Values
                .Select(g => (Group: g, Release: releases.GetValueOrDefault(g.ReleaseId!.Value)))
                .OrderByDescending(b => b.Release?.CreatedAt).Take(PlayStats.MaxRows)
                .Select(b => new ReleasePlays(b.Group.ReleaseId!.Value, b.Release?.Version, b.Release?.CreatedAt,
                    b.Group.Plays, b.Group.MedianTime, b.Group.MedianLoad, b.Group.WithErrors))],
            [.. errors.Select(e => new ErrorPlays(e.Key.ReleaseId, e.Key.Type, e.Key.File, e.Key.Line, e.Key.Column,
                e.Plays, e.LastDay))]);

        List<PlayShare> Shares(int of, Func<PlayGroup, string?> name) =>
            [.. groups.Where(g => g.Of == of).Select(g => new PlayShare(name(g), g.Plays))
                .OrderByDescending(s => s.Plays).ThenBy(s => s.Name, StringComparer.Ordinal).Take(PlayStats.MaxRows)];
    }

    public async Task<IReadOnlyList<RecentPlay>> RecentAsync(string subject, int take, CancellationToken ct = default)
    {
        // Discard unavailable versions before limiting the list. The query handler still
        // checks current audience and purchase rights for each returned candidate.
        var published = db.Games.PublishedArtifacts(db.GameReleases);
        return await db.PlayerRecentGames.AsNoTracking()
            .Where(r => r.Subject == subject && published.Any(g => g.Id == r.GameId))
            .OrderByDescending(r => r.LastPlayedAt).ThenBy(r => r.GameId)
            .Take(take)
            .Select(r => new RecentPlay(r.GameId, r.LastPlayedAt))
            .ToListAsync(ct);
    }
}
