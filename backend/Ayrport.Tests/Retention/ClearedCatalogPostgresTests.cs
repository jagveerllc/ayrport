using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Ayrport.Tests.Retention;

/// <summary>
/// An installation with content from before schema 3 starts over in its own database: an operator runs
/// tools/artifacts/clear-catalog.sql, before or after the migrations, and the app then takes new titles.
/// </summary>
public sealed class ClearedCatalogPostgresTests
{
    private const string Before = "20261230082955_CommunityRemixes";
    private const string Publisher = "starts-over";

    /// <summary>The seeded tables that stay. Every other one is emptied.</summary>
    private static readonly string[] Kept =
    [
        "AgentKeys", "CreatorWithdrawals", "DeletedAccounts", "DownloadUsage", "FeatureReceipts", "FeedCursors", "MediaCharges",
        "NamedPlayers", "NotificationStates", "PlanEnds", "ProfileRelations", "Profiles", "ProviderReservations", "RetentionPolicies",
        "UsageSettlements", "WorkspaceAddresses", "WorkspaceDeliveryUsage", "WorkspaceRetention", "__EFMigrationsHistory"
    ];

    private sealed class PsqlTheoryAttribute : TheoryAttribute
    {
        public PsqlTheoryAttribute()
        {
            if (!PostgresFactAttribute.IsConfigured) Skip = PostgresFactAttribute.SkipReason;
            else if (Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator)
                .Any(folder => File.Exists(Path.Combine(folder, "psql"))) != true) Skip = "Install psql, PostgreSQL's client.";
        }
    }

    [PsqlTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_installation_starts_over_with_an_empty_catalog(bool migrated)
    {
        await using var database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        await using var db = TeamPeople.Open(database.ConnectionString);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Before);
        await using (var source = NpgsqlDataSource.Create(database.ConnectionString))
        await using (var seed = source.CreateCommand(Content))
            await seed.ExecuteNonQueryAsync();
        if (migrated) await migrator.MigrateAsync();
        var before = await RowsAsync(database);
        Assert.Empty(Kept.Except(before.Where(t => t.Value != "").Select(t => t.Key)));

        // It says what is missing, and changes nothing.
        async Task RefusedAsync(string reason, params string[] variables)
        {
            var (code, output) = await PsqlAsync(database, "clear-catalog.sql", variables);
            Assert.True(code != 0 && output.Contains(reason, StringComparison.Ordinal), output);
            Assert.Equal(before, await RowsAsync(database));
        }
        await RefusedAsync("confirm=empty");
        await RefusedAsync("2 titles are or were for sale", "confirm=empty");
        await db.Database.ExecuteSqlRawAsync("""CREATE TABLE "Added" ("GameId" uuid REFERENCES "Games")""");
        before["Added"] = "";
        await RefusedAsync("whether these tables are emptied: Added", "confirm=empty", "sales=settled");
        await db.Database.ExecuteSqlRawAsync("""DROP TABLE "Added" """);
        before.Remove("Added");

        var cleared = await PsqlAsync(database, "clear-catalog.sql", "confirm=empty", "sales=settled");
        Assert.True(cleared.Code == 0, cleared.Output);
        Assert.Matches(@"emptied \| Games +\| +6 \| +0\n", cleared.Output);
        Assert.Matches(@"kept +\| AgentKeys +\| +1 \| +1\n", cleared.Output);
        Assert.Equal(before.ToDictionary(t => t.Key, t => Kept.Contains(t.Key) ? t.Value : ""), await RowsAsync(database));

        await migrator.MigrateAsync();
        await ReadyAsync(database);
        await PublishAsync(database);
        await ReadyAsync(database);
        // What is left of a title that was deleted long ago doesn't matter.
        await db.Database.ExecuteSqlRawAsync("""UPDATE "Games" SET "Kind" = 'poem', "RetiredAt" = now(), "ActiveReleaseId" = NULL""");
        await ReadyAsync(database);
    }

    private static async Task ReadyAsync(TemporaryDatabase database)
    {
        var (code, output) = await PsqlAsync(database, "check-cutover.sql");
        Assert.True(code == 0, output);
    }

    /// <summary>Uploads a version of a new title, publishes it, and opens it as a guest.</summary>
    private static async Task PublishAsync(TemporaryDatabase database)
    {
        var root = Directory.CreateTempSubdirectory("ayrport-cleared-");
        var accounts = new TestAccounts();
        var workspace = accounts.Personal(Publisher);
        accounts.Publish(workspace);
        AyrportApiFactory Server(string? subject) => new(new()
        {
            ["ConnectionStrings:Database"] = database.ConnectionString,
            ["Storage:Mode"] = "local", ["Storage:Root"] = root.FullName,
            ["Processing:Mode"] = "local",
            ["Processing:ProcessorPath"] = Path.Combine(AppContext.BaseDirectory, "Ayrport.Processor.dll"),
            ["GameDelivery:Enabled"] = "true", ["GameDelivery:RootDomain"] = "games.example.test",
            ["GameDelivery:Scheme"] = "https", ["GameDelivery:AppOrigin"] = "https://app.example.test"
        }, configure: builder => builder.UseTestSubject(subject!)) { Accounts = accounts };
        try
        {
            await using var app = Server(Publisher);
            await using var open = Server(null);
            using var publisher = app.CreateClient();
            using var guest = open.CreateClient();
            async Task<JsonElement> SendAsync(HttpMethod method, string path, HttpContent? content, HttpClient? client = null)
            {
                using var request = new HttpRequestMessage(method, path) { Content = content };
                if (content is ByteArrayContent) request.Headers.Add("Ayrport-Release-Schema", "3");
                using var response = await (client ?? publisher).SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Assert.True(response.IsSuccessStatusCode, $"{method} {path}: {(int)response.StatusCode} {body}");
                return JsonDocument.Parse(body).RootElement;
            }

            Assert.Empty((await SendAsync(HttpMethod.Get, "/api/games", null, guest)).GetProperty("items").EnumerateArray());
            var titles = $"/api/workspaces/{workspace}/games";
            var title = await SendAsync(HttpMethod.Post, titles, JsonContent.Create(new { title = "Snow", description = "A new start" }));
            var path = $"{titles}/{title.GetProperty("id").GetString()}";
            var zip = new ByteArrayContent(Package());
            zip.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            var upload = (await SendAsync(HttpMethod.Post, path + "/uploads", zip)).GetProperty("id").GetGuid();
            await ProcessAsync(app, upload);

            await SendAsync(HttpMethod.Put, path + "/active-release", JsonContent.Create(new { releaseId = upload }));
            var current = await SendAsync(HttpMethod.Get, path, null);
            await SendAsync(HttpMethod.Put, path, JsonContent.Create(new
            {
                stateToken = current.GetProperty("stateToken").GetString(), title = "Snow", description = "A new start", audience = "Public"
            }));
            await using var scope = app.Services.CreateAsyncScope();
            var game = await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().Games.AsNoTracking().SingleAsync();
            await SendAsync(HttpMethod.Put, path + "/publication", JsonContent.Create(PublicationBody.For(game)));

            Assert.Equal("Snow", Assert.Single((await SendAsync(HttpMethod.Get, "/api/games", null, guest))
                .GetProperty("items").EnumerateArray()).GetProperty("title").GetString());
            Assert.StartsWith("https://g-l", (await SendAsync(HttpMethod.Post, $"/api/games/{game.Id}/launch", null, guest))
                .GetProperty("embedUrl").GetString());
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task ProcessAsync(AyrportApiFactory app, Guid upload)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var uploads = scope.ServiceProvider.GetRequiredService<AyrportDbContext>().GameUploads.AsNoTracking().Where(u => u.Id == upload);
        using var worker = ActivatorUtilities.CreateInstance<LocalProcessingWorker>(app.Services);
        await worker.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            while (await uploads.AnyAsync(u => u.Status == GameUploadStatus.Pending || u.Status == GameUploadStatus.Processing, timeout.Token))
                await Task.Delay(100, timeout.Token);
        }
        finally { await worker.StopAsync(default); }
        Assert.Equal(GameUploadStatus.Ready, (await uploads.SingleAsync()).Status);
    }

    private static byte[] Package()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, text) in new[] { ("index.html", "<html>snow</html>"), ("ayrport-game.json", ArtifactOutput.DefaultManifest) })
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(text);
            }
        return stream.ToArray();
    }

    /// <summary>A digest of every table's rows; empty for a table without any.</summary>
    private static async Task<Dictionary<string, string>> RowsAsync(TemporaryDatabase database)
    {
        await using var source = NpgsqlDataSource.Create(database.ConnectionString);
        async Task<List<string>> ReadAsync(string sql)
        {
            await using var command = source.CreateCommand(sql);
            await using var reader = await command.ExecuteReaderAsync();
            List<string> values = [];
            while (await reader.ReadAsync()) values.Add(reader.GetString(0));
            return values;
        }
        var rows = new Dictionary<string, string>();
        foreach (var table in await ReadAsync("SELECT tablename::text FROM pg_tables WHERE schemaname = 'public'"))
            rows[table] = (await ReadAsync(
                $"""SELECT coalesce(md5(string_agg(r::text, '|' ORDER BY r::text)), '') FROM "{table}" r"""))[0];
        return rows;
    }

    private static async Task<(int Code, string Output)> PsqlAsync(TemporaryDatabase database, string script, params string[] variables)
    {
        var server = new NpgsqlConnectionStringBuilder(database.ConnectionString);
        var start = new ProcessStartInfo("psql", ["-X", "-q", .. variables.SelectMany(v => new[] { "-v", v }),
            "-f", Path.Combine(Repository.Root, "tools", "artifacts", script)])
        {
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var (name, value) in new[] { ("PGHOST", server.Host), ("PGPORT", $"{server.Port}"), ("PGDATABASE", server.Database),
            ("PGUSER", server.Username), ("PGPASSWORD", server.Password) }) start.Environment[name] = value;
        using var psql = Process.Start(start)!;
        var (output, error) = (psql.StandardOutput.ReadToEndAsync(), psql.StandardError.ReadToEndAsync());
        await psql.WaitForExitAsync();
        return (psql.ExitCode, await output + await error);
    }

    /// <summary>
    /// What 0.59.0 kept of five kinds of titles, with a deleted poem, a game and a poem for sale, and what players and visitors left on
    /// them. Then one row of everything that stays.
    /// </summary>
    private const string Content = """
        CREATE TEMP TABLE old AS SELECT kind, retired, sold, md5('title ' || kind || retired)::uuid AS id, md5('release ' || kind || retired)::uuid AS release
        FROM (VALUES ('game', false, true), ('story', false, false), ('poem', false, true), ('image', false, false), ('track', false, false),
            ('poem', true, false)) AS t (kind, retired, sold);
        INSERT INTO "Games" ("Id", "Kind", "WorkspaceId", "Slug", "Title", "LiveTitle", "Description", "Audience", "IsPublished", "ActiveReleaseId",
            "FirstPublishedAt", "PublishedAt", "RetiredAt", "MobileFriendly", "LiveMobileFriendly", "Work", "LiveWork", "IsFeatured", "CreatorProduct",
            "CreatorSale", "CreatorPrice", "CreatedAt", "UpdatedAt")
        SELECT id, kind, 'ws_old', id::text, 'Old ' || kind, 'Old ' || kind, '', 'Public', NOT retired, CASE WHEN NOT retired THEN release END,
            now(), now(), CASE WHEN retired THEN now() END, false, false, work, work, kind = 'story', CASE WHEN sold THEN 'ayrport' END,
            sold AND kind = 'game', CASE WHEN sold THEN 500 ELSE 0 END, now(), now()
        FROM old CROSS JOIN LATERAL (SELECT CASE WHEN kind <> 'game' THEN '{"Author":"Ada","Language":"en","Minutes":3}'::jsonb END AS work) w;
        INSERT INTO "GameReleases" ("Id", "GameId", "Sha256", "StorageKey", "IsValidated", "CreatedAt", "NativeJson", "NativeBytes", "StoryManifestJson")
        SELECT release, id, repeat('a', 64), 'releases/' || release, NOT retired, now(),
            CASE WHEN kind IN ('poem', 'image', 'track') AND NOT retired THEN '{"schemaVersion":1}' END, 19, CASE WHEN kind = 'story' THEN '{"schemaVersion":1}'::jsonb END
        FROM old;
        INSERT INTO "ReleaseFiles" ("ReleaseId", "Path", "Bytes", "Sha256") SELECT release, 'index.html', 10, repeat('b', 64) FROM old WHERE kind IN ('game', 'story');
        INSERT INTO "ReleaseGamelets" ("ReleaseId", "Slug", "Title", "Objective", "Sha256", "Position", "DurationSeconds")
        SELECT release, 'first', 'First', 'Jump', repeat('c', 64), 0, 30 FROM old WHERE kind = 'game';
        INSERT INTO "Gamelets" ("Id", "GameId", "Slug", "Slot", "StateToken", "CreatedAt") SELECT release, id, 'first', 1, id, now() FROM old WHERE kind = 'game';
        INSERT INTO "GameletRevisions" ("Id", "GameletId", "ReleaseId", "Title", "Objective", "DurationSeconds", "Sha256", "CreatedAt")
        SELECT id, release, release, 'First', 'Jump', 30, repeat('c', 64), now() FROM old WHERE kind = 'game';
        UPDATE "Gamelets" SET "ActiveRevisionId" = "GameId";
        INSERT INTO "GameUploads" ("Id", "GameId", "WorkspaceId", "CreatedBySubject", "Status", "ArchiveBytes", "ArchiveSha256", "ArchivePath", "ReleaseId", "CreatedAt")
        SELECT release, id, 'ws_old', 'maker', 'Ready', 10, repeat('a', 64), '', release, now() FROM old WHERE kind = 'game';
        INSERT INTO "GameMedia" ("Id", "GameId", "Kind", "Position", "AltText", "Status", "SourceFormat", "SourceWidth", "SourceHeight", "SourceBytes",
            "SourceSha256", "CreatedBySubject", "CreatedAt", "IsLive", "LiveKind", "LivePosition")
        SELECT id, id, 'Screenshot', 0, '', 'Ready', 'Png', 1, 1, 1, repeat('d', 64), 'maker', now(), true, 'Screenshot', 0 FROM old;
        INSERT INTO "GameMediaRenditions" ("MediaId", "Name", "Width", "Height", "Bytes", "Sha256") SELECT id, 'full', 1, 1, 1, repeat('d', 64) FROM old;
        INSERT INTO "AudioAssets" ("Id", "GameId", "Status", "Format", "ClipBytes", "Bytes", "DurationSeconds", "Waveform", "CreatedAt")
        SELECT id, id, 'Ready', 'mp3', 0, 10, 60, '{}', now() FROM old WHERE kind = 'track';
        INSERT INTO "WorkDraftFiles" ("Id", "GameId", "Sha256", "Bytes", "Stored") SELECT id, id, repeat('e', 64), 10, true FROM old WHERE kind = 'story';
        INSERT INTO "WorkDrafts" ("GameId", "Content", "Bytes", "Revision", "UpdatedAt")
        SELECT id, '{"kit":"lantern-1"}', 19, id, now() FROM old WHERE kind IN ('game', 'story');
        INSERT INTO "GameSaves" ("GameId", "Subject", "Slot", "DataJson", "Revision", "UpdatedAt") SELECT id, 'reader', 'main', '{}', id, now() FROM old;
        INSERT INTO "GamePreferences" ("GameId", "Subject", "DataJson", "Revision", "UpdatedAt") SELECT id, 'reader', '{}', 1, now() FROM old;
        INSERT INTO "GameLikes" ("GameId", "Subject", "CreatedAt") SELECT id, 'reader', now() FROM old;
        INSERT INTO "Bookmarks" ("GameId", "Owner", "SavedAt") SELECT id, 'reader', now() FROM old;
        INSERT INTO "PlayerRecentGames" ("GameId", "Subject", "LastPlayedAt", "Plays") SELECT id, 'reader', now(), 1 FROM old;
        INSERT INTO "GamePlayDays" ("GameId", "Day", "Plays", "SignedInPlays", "Players") SELECT id, now(), 1, 1, 1 FROM old;
        INSERT INTO "GamePlayGrants" ("GameId", "Subject", "Email") SELECT id, 'friend', 'friend@example.com' FROM old;
        INSERT INTO "GameBoards" ("GameId", "Board", "Order", "Format", "Decimals", "CreatedAt", "UpdatedAt")
        SELECT id, 'main', 'descending', 'integer', 0, now(), now() FROM old WHERE kind = 'game';
        INSERT INTO "GameScores" ("GameId", "Preview", "Board", "Subject", "PlayerId", "Score", "UpdatedAt")
        SELECT id, false, 'main', 'reader', 'p1', 77, now() FROM old WHERE kind = 'game';
        INSERT INTO "GameComments" ("GameId", "Id", "AuthorSubject", "Body", "State", "CreatedAt") SELECT id, id, 'reader', 'Good', 'visible', now() FROM old;
        INSERT INTO "NotificationReads" ("Subject", "ItemId", "ReadAt") SELECT 'maker', id, now() FROM old;
        INSERT INTO "Exhibitions" ("Id", "Owner", "Title", "Introduction", "Visibility", "ItemsJson", "WorkIds", "Kinds", "Revision", "UpdatedAt")
        SELECT md5('winter')::uuid, 'reader', 'Winter', '', 'public', json_agg(json_build_object('id', id))::text, array_agg(id), array_agg(DISTINCT kind), 1, now() FROM old;
        INSERT INTO "SavedCollections" ("Owner", "CollectionId", "SavedAt") VALUES ('friend', md5('winter')::uuid, now());
        INSERT INTO "Jams" ("Id", "Title", "Theme", "Description", "StartsAt", "EndsAt", "VotingEndsAt") VALUES (md5('jam')::uuid, 'Jam', 'Ice', '', now(), now(), now());
        INSERT INTO "JamEntries" ("JamId", "GameId", "WorkspaceId", "EnteredAt") SELECT md5('jam')::uuid, id, 'ws_old', now() FROM old WHERE kind = 'game';

        INSERT INTO "AgentKeys" ("Id", "Subject", "WorkspaceId", "Name", "Prefix", "Hash", "Scopes", "CreatedAt", "ExpiresAt")
        VALUES (md5('key')::uuid, 'maker', 'ws_old', 'Uploads', 'ayk_', repeat('f', 64), '{}', now(), now() + interval '1 day');
        INSERT INTO "NamedPlayers" ("Subject") VALUES ('reader');
        INSERT INTO "NotificationStates" ("Subject", "SeenAt", "ReadUpTo") VALUES ('reader', now(), now());
        INSERT INTO "Profiles" ("Id", "Kind", "Sub", "Handle", "OldHandles", "Links", "Hidden") VALUES ('ws_old', 'person', 'maker', 'maker', '{}', '{}', false);
        INSERT INTO "ProfileRelations" ("SourceId", "Kind", "TargetId", "Since", "MadeHere") VALUES ('ws_reader', 'follow', 'ws_old', now(), true);
        INSERT INTO "WorkspaceAddresses" ("Slug", "WorkspaceId", "Revision") VALUES ('maker', 'ws_old', 1);
        INSERT INTO "DeletedAccounts" ("Subject", "EventId", "DeletedAt", "RecordedAt", "ErasedAt") VALUES ('gone', 1, now(), now(), now());
        INSERT INTO "FeedCursors" ("Feed", "Position") VALUES ('accounts', 7);
        INSERT INTO "PlanEnds" ("Subject", "At") VALUES ('maker', now());
        INSERT INTO "RetentionPolicies" ("Category", "EnabledAt") VALUES ('OrphanedUploads', now());
        INSERT INTO "WorkspaceRetention" ("WorkspaceId") VALUES ('ws_old');
        INSERT INTO "FeatureReceipts" ("RequestId", "Fingerprint", "Revision", "AppliedAt") VALUES (md5('feature')::uuid, '', '', now());
        INSERT INTO "DownloadUsage" ("WorkspaceId", "Month", "Bytes") VALUES ('ws_old', now(), 10);
        INSERT INTO "WorkspaceDeliveryUsage" ("WorkspaceId", "Month", "Bytes", "UpdatedAt") VALUES ('ws_old', now(), 10, now());
        INSERT INTO "UsageSettlements" ("ReservationId", "Quantity", "DueAt") VALUES ('r1', 1, now());
        INSERT INTO "MediaCharges" ("Id", "Request", "CreatedAt", "Unconfirmed", "CostMicros") VALUES (md5('charge')::uuid, 'r1', now(), false, 5);
        INSERT INTO "ProviderReservations" ("Receipt", "Started", "Tokens") VALUES ('r1', now(), 5);
        INSERT INTO "CreatorWithdrawals" ("Product", "Title", "Release") SELECT 'ayrport', id, release FROM old WHERE kind = 'game';
        """;
}
