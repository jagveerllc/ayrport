using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,");

            migrationBuilder.CreateTable(
                name: "ApiKeys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Prefix = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Permissions = table.Column<string[]>(type: "text[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiKeys", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DeletedAccounts",
                columns: table => new
                {
                    Subject = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    EventId = table.Column<long>(type: "bigint", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ErasedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeletedAccounts", x => x.Subject);
                });

            migrationBuilder.CreateTable(
                name: "Exhibitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Owner = table.Column<string>(type: "text", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Introduction = table.Column<string>(type: "text", nullable: false),
                    Visibility = table.Column<string>(type: "text", nullable: false),
                    ItemsJson = table.Column<string>(type: "text", nullable: false),
                    CoverId = table.Column<Guid>(type: "uuid", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    HiddenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Exhibitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FeedCursors",
                columns: table => new
                {
                    Feed = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Position = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeedCursors", x => x.Feed);
                });

            migrationBuilder.CreateTable(
                name: "Games",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false, defaultValue: "game"),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Slug = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Audience = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    IsPublished = table.Column<bool>(type: "boolean", nullable: false),
                    ActiveReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    HiddenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    MetadataRevision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Genres = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    Controls = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, defaultValue: ""),
                    InputDevices = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    Players = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    Tags = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    MobileFriendly = table.Column<bool>(type: "boolean", nullable: false),
                    PublisherName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, defaultValue: ""),
                    DisplayMode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "wide"),
                    FirstPublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LiveMetadataRevision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    LiveTitle = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, defaultValue: ""),
                    LiveDescription = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false, defaultValue: ""),
                    LiveGenres = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    LiveControls = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, defaultValue: ""),
                    LiveInputDevices = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    LivePlayers = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    LiveTags = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    LiveNames = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    LiveMobileFriendly = table.Column<bool>(type: "boolean", nullable: false),
                    LivePublisherName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, defaultValue: ""),
                    AchievementsJson = table.Column<string>(type: "text", nullable: true),
                    LiveAchievementsJson = table.Column<string>(type: "text", nullable: true),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    LiveStory = table.Column<string>(type: "jsonb", nullable: true),
                    Story = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Games", x => x.Id);
                    table.CheckConstraint("CK_Games_PublicationKind", "(\"Kind\" IN ('game', 'poem', 'image', 'track') AND \"Story\" IS NULL AND \"LiveStory\" IS NULL) OR (\"Kind\" = 'story' AND \"Story\" IS NOT NULL AND \"LiveStory\" IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "HiddenProfiles",
                columns: table => new
                {
                    WorkspaceId = table.Column<string>(type: "text", nullable: false),
                    Subject = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HiddenProfiles", x => x.WorkspaceId);
                });

            migrationBuilder.CreateTable(
                name: "PlayerNames",
                columns: table => new
                {
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayerNames", x => x.Subject);
                });

            migrationBuilder.CreateTable(
                name: "RetentionPolicies",
                columns: table => new
                {
                    Category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    EnabledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RetentionPolicies", x => x.Category);
                });

            migrationBuilder.CreateTable(
                name: "UsageSettlements",
                columns: table => new
                {
                    ReservationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(28,9)", precision: 28, scale: 9, nullable: false),
                    DueAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UsageSettlements", x => x.ReservationId);
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceDeliveryUsage",
                columns: table => new
                {
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Month = table.Column<DateOnly>(type: "date", nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceDeliveryUsage", x => new { x.WorkspaceId, x.Month });
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceRetention",
                columns: table => new
                {
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PublishingLostAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UnknownSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceRetention", x => x.WorkspaceId);
                });

            migrationBuilder.CreateTable(
                name: "AudioAssets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Format = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    ClipAudioId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClipStartSeconds = table.Column<int>(type: "integer", nullable: true),
                    ClipDurationSeconds = table.Column<int>(type: "integer", nullable: true),
                    ClipBytes = table.Column<long>(type: "bigint", nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    DurationSeconds = table.Column<int>(type: "integer", nullable: false),
                    Waveform = table.Column<int[]>(type: "integer[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CleanedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AudioAssets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AudioAssets_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Bookmarks",
                columns: table => new
                {
                    Owner = table.Column<string>(type: "text", nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    SavedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Bookmarks", x => new { x.Owner, x.GameId });
                    table.ForeignKey(
                        name: "FK_Bookmarks_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DiscussionSettings",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiscussionSettings", x => x.GameId);
                    table.ForeignKey(
                        name: "FK_DiscussionSettings_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameAchievementUnlocks",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Preview = table.Column<bool>(type: "boolean", nullable: false),
                    SubjectHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Achievement = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    UnlockedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameAchievementUnlocks", x => new { x.GameId, x.Preview, x.SubjectHash, x.Achievement });
                    table.ForeignKey(
                        name: "FK_GameAchievementUnlocks_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameBoards",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Board = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Title = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    Order = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Format = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Decimals = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameBoards", x => new { x.GameId, x.Board });
                    table.ForeignKey(
                        name: "FK_GameBoards_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameComments",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RootId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReplyToId = table.Column<Guid>(type: "uuid", nullable: true),
                    AuthorSubject = table.Column<string>(type: "text", nullable: true),
                    ClientRequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    Body = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Spoiler = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    State = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    HiddenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameComments", x => new { x.GameId, x.Id });
                    table.CheckConstraint("CK_GameComments_Parent", "(\"RootId\" IS NULL AND \"ReplyToId\" IS NULL) OR\n(\"RootId\" IS NOT NULL AND \"ReplyToId\" IS NOT NULL AND \"Id\" <> \"ReplyToId\" AND \"Id\" <> \"RootId\")");
                    table.CheckConstraint("CK_GameComments_State", "\"State\" IN ('visible', 'hidden', 'withdrawn')");
                    table.ForeignKey(
                        name: "FK_GameComments_GameComments_GameId_ReplyToId",
                        columns: x => new { x.GameId, x.ReplyToId },
                        principalTable: "GameComments",
                        principalColumns: new[] { "GameId", "Id" });
                    table.ForeignKey(
                        name: "FK_GameComments_GameComments_GameId_RootId",
                        columns: x => new { x.GameId, x.RootId },
                        principalTable: "GameComments",
                        principalColumns: new[] { "GameId", "Id" });
                    table.ForeignKey(
                        name: "FK_GameComments_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameDayPlayers",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    SubjectHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameDayPlayers", x => new { x.GameId, x.Day, x.SubjectHash });
                    table.ForeignKey(
                        name: "FK_GameDayPlayers_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameLaunches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApprovedStory = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ContinueRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Preview = table.Column<bool>(type: "boolean", nullable: false),
                    TicketHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SessionHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    TicketExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SessionExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RedeemedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ServedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LoadMilliseconds = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameLaunches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GameLaunches_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameLikes",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameLikes", x => new { x.GameId, x.Subject });
                    table.ForeignKey(
                        name: "FK_GameLikes_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameLoadTimes",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Bucket = table.Column<short>(type: "smallint", nullable: false),
                    Plays = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameLoadTimes", x => new { x.GameId, x.Day, x.Bucket });
                    table.ForeignKey(
                        name: "FK_GameLoadTimes_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameMedia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    AltText = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    Caption = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ErrorCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SourceFormat = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    SourceWidth = table.Column<int>(type: "integer", nullable: false),
                    SourceHeight = table.Column<int>(type: "integer", nullable: false),
                    SourceBytes = table.Column<long>(type: "bigint", nullable: false),
                    SourceSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedBySubject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ArtifactsDeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    IsLive = table.Column<bool>(type: "boolean", nullable: false),
                    LiveKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    LivePosition = table.Column<int>(type: "integer", nullable: false),
                    LiveAltText = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false, defaultValue: ""),
                    LiveCaption = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameMedia", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GameMedia_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GamePlayDays",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Plays = table.Column<int>(type: "integer", nullable: false),
                    SignedInPlays = table.Column<int>(type: "integer", nullable: false),
                    Players = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GamePlayDays", x => new { x.GameId, x.Day });
                    table.ForeignKey(
                        name: "FK_GamePlayDays_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GamePlayGrants",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GamePlayGrants", x => new { x.GameId, x.Subject });
                    table.ForeignKey(
                        name: "FK_GamePlayGrants_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GamePreferences",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    DataJson = table.Column<string>(type: "jsonb", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GamePreferences", x => new { x.GameId, x.Subject });
                    table.ForeignKey(
                        name: "FK_GamePreferences_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameReleases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NativeJson = table.Column<string>(type: "text", nullable: true),
                    NativeBytes = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    StoryManifestJson = table.Column<string>(type: "jsonb", nullable: true),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    StorageKey = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    IsValidated = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ValidatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    InactiveSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameReleases", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GameReleases_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameRooms",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Preview = table.Column<bool>(type: "boolean", nullable: false),
                    Creator = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameRooms", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GameRooms_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameSaveMutations",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    RequestKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Slot = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DataSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Precondition = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameSaveMutations", x => new { x.GameId, x.Subject, x.RequestKey });
                    table.ForeignKey(
                        name: "FK_GameSaveMutations_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameSaves",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Slot = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DataJson = table.Column<string>(type: "jsonb", nullable: false),
                    Revision = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameSaves", x => new { x.GameId, x.Subject, x.Slot });
                    table.ForeignKey(
                        name: "FK_GameSaves_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameShareInvitations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AccessExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    InvitedBySubject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    InvitedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RespondedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RespondedBySubject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameShareInvitations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GameShareInvitations_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameUploads",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedBySubject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ArchiveBytes = table.Column<long>(type: "bigint", nullable: false),
                    ArchiveSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ArchivePath = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    ErrorCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ArtifactsDeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReleaseCopiesPending = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameUploads", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GameUploads_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PlayerRecentGames",
                columns: table => new
                {
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastPlayedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Plays = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayerRecentGames", x => new { x.Subject, x.GameId });
                    table.ForeignKey(
                        name: "FK_PlayerRecentGames_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameScores",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Preview = table.Column<bool>(type: "boolean", nullable: false),
                    Board = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    PlayerId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Score = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameScores", x => new { x.GameId, x.Preview, x.Board, x.Subject });
                    table.ForeignKey(
                        name: "FK_GameScores_GameBoards_GameId_Board",
                        columns: x => new { x.GameId, x.Board },
                        principalTable: "GameBoards",
                        principalColumns: new[] { "GameId", "Board" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_GameScores_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CommentLikes",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    CommentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommentLikes", x => new { x.GameId, x.CommentId, x.Subject });
                    table.ForeignKey(
                        name: "FK_CommentLikes_GameComments_GameId_CommentId",
                        columns: x => new { x.GameId, x.CommentId },
                        principalTable: "GameComments",
                        principalColumns: new[] { "GameId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameMediaRenditions",
                columns: table => new
                {
                    MediaId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Width = table.Column<int>(type: "integer", nullable: false),
                    Height = table.Column<int>(type: "integer", nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameMediaRenditions", x => new { x.MediaId, x.Name });
                    table.ForeignKey(
                        name: "FK_GameMediaRenditions_GameMedia_MediaId",
                        column: x => x.MediaId,
                        principalTable: "GameMedia",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseFiles",
                columns: table => new
                {
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Path = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    BrotliBytes = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseFiles", x => new { x.ReleaseId, x.Path });
                    table.ForeignKey(
                        name: "FK_ReleaseFiles_GameReleases_ReleaseId",
                        column: x => x.ReleaseId,
                        principalTable: "GameReleases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseGamelets",
                columns: table => new
                {
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Slug = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Title = table.Column<string>(type: "character varying(640)", maxLength: 640, nullable: false),
                    Objective = table.Column<string>(type: "character varying(1600)", maxLength: 1600, nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    DurationSeconds = table.Column<int>(type: "integer", nullable: false),
                    AchievementId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    RouteId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Suitability = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    ContentNotes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseGamelets", x => new { x.ReleaseId, x.Slug });
                    table.ForeignKey(
                        name: "FK_ReleaseGamelets_GameReleases_ReleaseId",
                        column: x => x.ReleaseId,
                        principalTable: "GameReleases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameRoomMessages",
                columns: table => new
                {
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    PlayerId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    RequestId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DataJson = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameRoomMessages", x => new { x.RoomId, x.Sequence });
                    table.ForeignKey(
                        name: "FK_GameRoomMessages_GameRooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "GameRooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameRoomPlayers",
                columns: table => new
                {
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    SeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameRoomPlayers", x => new { x.RoomId, x.Subject });
                    table.ForeignKey(
                        name: "FK_GameRoomPlayers_GameRooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "GameRooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameSocketTickets",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Preview = table.Column<bool>(type: "boolean", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameSocketTickets", x => x.Hash);
                    table.ForeignKey(
                        name: "FK_GameSocketTickets_GameRooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "GameRooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameletCompletions",
                columns: table => new
                {
                    GameletId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    RevisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameletCompletions", x => new { x.Subject, x.GameletId });
                });

            migrationBuilder.CreateTable(
                name: "GameletLaunches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    GameletId = table.Column<Guid>(type: "uuid", nullable: false),
                    RevisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Preview = table.Column<bool>(type: "boolean", nullable: false),
                    IssuedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TicketHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SessionHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    RedeemedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ServedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameletLaunches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GameletRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GameletId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    Title = table.Column<string>(type: "character varying(640)", maxLength: 640, nullable: false),
                    Objective = table.Column<string>(type: "character varying(1600)", maxLength: 1600, nullable: false),
                    DurationSeconds = table.Column<int>(type: "integer", nullable: false),
                    AchievementId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameletRevisions", x => x.Id);
                    table.UniqueConstraint("AK_GameletRevisions_GameletId_Id", x => new { x.GameletId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "Gamelets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Slug = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Slot = table.Column<int>(type: "integer", nullable: false),
                    ActiveRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    StateToken = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Gamelets", x => x.Id);
                    table.CheckConstraint("CK_Gamelets_Slot", "\"Slot\" BETWEEN 1 AND 20");
                    table.ForeignKey(
                        name: "FK_Gamelets_GameletRevisions_Id_ActiveRevisionId",
                        columns: x => new { x.Id, x.ActiveRevisionId },
                        principalTable: "GameletRevisions",
                        principalColumns: new[] { "GameletId", "Id" });
                    table.ForeignKey(
                        name: "FK_Gamelets_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_ExpiresAt",
                table: "ApiKeys",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_Hash",
                table: "ApiKeys",
                column: "Hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_Subject",
                table: "ApiKeys",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_WorkspaceId_Subject",
                table: "ApiKeys",
                columns: new[] { "WorkspaceId", "Subject" });

            migrationBuilder.CreateIndex(
                name: "IX_AudioAssets_GameId",
                table: "AudioAssets",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_AudioAssets_Status_CreatedAt",
                table: "AudioAssets",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Bookmarks_GameId",
                table: "Bookmarks",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_CommentLikes_Subject",
                table: "CommentLikes",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_DeletedAccounts_RecordedAt",
                table: "DeletedAccounts",
                column: "RecordedAt",
                filter: "\"ErasedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Exhibitions_Owner_UpdatedAt",
                table: "Exhibitions",
                columns: new[] { "Owner", "UpdatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Exhibitions_Visibility_UpdatedAt",
                table: "Exhibitions",
                columns: new[] { "Visibility", "UpdatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_GameAchievementUnlocks_SubjectHash",
                table: "GameAchievementUnlocks",
                column: "SubjectHash");

            migrationBuilder.CreateIndex(
                name: "IX_GameComments_AuthorSubject_CreatedAt",
                table: "GameComments",
                columns: new[] { "AuthorSubject", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_GameComments_GameId_AuthorSubject_ClientRequestId",
                table: "GameComments",
                columns: new[] { "GameId", "AuthorSubject", "ClientRequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameComments_GameId_ReplyToId",
                table: "GameComments",
                columns: new[] { "GameId", "ReplyToId" });

            migrationBuilder.CreateIndex(
                name: "IX_GameComments_GameId_RootId_CreatedAt_Id",
                table: "GameComments",
                columns: new[] { "GameId", "RootId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_GameComments_GameId_State",
                table: "GameComments",
                columns: new[] { "GameId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_GameComments_Id",
                table: "GameComments",
                column: "Id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameDayPlayers_Day",
                table: "GameDayPlayers",
                column: "Day");

            migrationBuilder.CreateIndex(
                name: "IX_GameDayPlayers_SubjectHash",
                table: "GameDayPlayers",
                column: "SubjectHash");

            migrationBuilder.CreateIndex(
                name: "IX_GameLaunches_GameId",
                table: "GameLaunches",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_GameLaunches_SessionExpiresAt",
                table: "GameLaunches",
                column: "SessionExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_GameLaunches_SessionHash",
                table: "GameLaunches",
                column: "SessionHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameLaunches_TicketHash",
                table: "GameLaunches",
                column: "TicketHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameletCompletions_GameId_Subject",
                table: "GameletCompletions",
                columns: new[] { "GameId", "Subject" });

            migrationBuilder.CreateIndex(
                name: "IX_GameletCompletions_GameletId",
                table: "GameletCompletions",
                column: "GameletId");

            migrationBuilder.CreateIndex(
                name: "IX_GameletLaunches_ExpiresAt",
                table: "GameletLaunches",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_GameletLaunches_RevisionId",
                table: "GameletLaunches",
                column: "RevisionId");

            migrationBuilder.CreateIndex(
                name: "IX_GameletLaunches_Subject",
                table: "GameletLaunches",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_GameletRevisions_GameletId_CreatedAt",
                table: "GameletRevisions",
                columns: new[] { "GameletId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Gamelets_GameId_Slot",
                table: "Gamelets",
                columns: new[] { "GameId", "Slot" },
                unique: true,
                filter: "\"RetiredAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Gamelets_GameId_Slug",
                table: "Gamelets",
                columns: new[] { "GameId", "Slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Gamelets_Id_ActiveRevisionId",
                table: "Gamelets",
                columns: new[] { "Id", "ActiveRevisionId" });

            migrationBuilder.CreateIndex(
                name: "IX_GameLikes_Subject",
                table: "GameLikes",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_GameLoadTimes_Day",
                table: "GameLoadTimes",
                column: "Day");

            migrationBuilder.CreateIndex(
                name: "IX_GameMedia_DeletedAt",
                table: "GameMedia",
                column: "DeletedAt",
                filter: "\"DeletedAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GameMedia_GameId_Kind_Position",
                table: "GameMedia",
                columns: new[] { "GameId", "Kind", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_GameMedia_Live",
                table: "GameMedia",
                column: "GameId",
                filter: "\"IsLive\"");

            migrationBuilder.CreateIndex(
                name: "IX_GameMedia_Status_CreatedAt",
                table: "GameMedia",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_GamePlayGrants_Id",
                table: "GamePlayGrants",
                column: "Id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GamePlayGrants_Subject",
                table: "GamePlayGrants",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_GameReleases_GameId_CreatedAt",
                table: "GameReleases",
                columns: new[] { "GameId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_GameReleases_InactiveSince",
                table: "GameReleases",
                column: "InactiveSince",
                filter: "\"IsValidated\" AND \"InactiveSince\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GameRoomMessages_PlayerId",
                table: "GameRoomMessages",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_GameRoomMessages_RoomId_PlayerId_RequestId",
                table: "GameRoomMessages",
                columns: new[] { "RoomId", "PlayerId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameRoomPlayers_Subject",
                table: "GameRoomPlayers",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_GameRooms_GameId_Preview_ExpiresAt",
                table: "GameRooms",
                columns: new[] { "GameId", "Preview", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Games_Audience_IsPublished",
                table: "Games",
                columns: new[] { "Audience", "IsPublished" });

            migrationBuilder.CreateIndex(
                name: "IX_Games_Kind_FirstPublishedAt_Id",
                table: "Games",
                columns: new[] { "Kind", "FirstPublishedAt", "Id" },
                filter: "\"IsPublished\" AND \"Audience\" = 'Public' AND \"RetiredAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Games_PublicCatalog",
                table: "Games",
                columns: new[] { "UpdatedAt", "Id" },
                descending: new bool[0],
                filter: "\"IsPublished\" AND \"Audience\" = 'Public' AND \"RetiredAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Games_Slug",
                table: "Games",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Games_WorkspaceId_UpdatedAt",
                table: "Games",
                columns: new[] { "WorkspaceId", "UpdatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_GameSaveMutations_CreatedAt",
                table: "GameSaveMutations",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_GameSaves_Subject",
                table: "GameSaves",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_GameScores_GameId_Board",
                table: "GameScores",
                columns: new[] { "GameId", "Board" });

            migrationBuilder.CreateIndex(
                name: "IX_GameScores_GameId_Preview_Board_Score",
                table: "GameScores",
                columns: new[] { "GameId", "Preview", "Board", "Score" });

            migrationBuilder.CreateIndex(
                name: "IX_GameShareInvitations_Email_GameId",
                table: "GameShareInvitations",
                columns: new[] { "Email", "GameId" },
                unique: true,
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_GameShareInvitations_GameId_Status",
                table: "GameShareInvitations",
                columns: new[] { "GameId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_GameShareInvitations_TokenHash",
                table: "GameShareInvitations",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameSocketTickets_ExpiresAt",
                table: "GameSocketTickets",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_GameSocketTickets_RoomId",
                table: "GameSocketTickets",
                column: "RoomId");

            migrationBuilder.CreateIndex(
                name: "IX_GameUploads_ArtifactsPending",
                table: "GameUploads",
                column: "FinishedAt",
                filter: "\"ArtifactsDeletedAt\" IS NULL AND \"FinishedAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GameUploads_GameId_CreatedAt",
                table: "GameUploads",
                columns: new[] { "GameId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_GameUploads_ReleaseCopiesPending",
                table: "GameUploads",
                column: "Id",
                filter: "\"ReleaseCopiesPending\"");

            migrationBuilder.CreateIndex(
                name: "IX_GameUploads_Status_CreatedAt",
                table: "GameUploads",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_HiddenProfiles_Subject",
                table: "HiddenProfiles",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_PlayerRecentGames_GameId",
                table: "PlayerRecentGames",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_PlayerRecentGames_LastPlayedAt",
                table: "PlayerRecentGames",
                column: "LastPlayedAt");

            migrationBuilder.CreateIndex(
                name: "IX_PlayerRecentGames_Subject_LastPlayedAt",
                table: "PlayerRecentGames",
                columns: new[] { "Subject", "LastPlayedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_UsageSettlements_DueAt",
                table: "UsageSettlements",
                column: "DueAt");

            migrationBuilder.AddForeignKey(
                name: "FK_GameletCompletions_Gamelets_GameletId",
                table: "GameletCompletions",
                column: "GameletId",
                principalTable: "Gamelets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_GameletLaunches_GameletRevisions_RevisionId",
                table: "GameletLaunches",
                column: "RevisionId",
                principalTable: "GameletRevisions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_GameletRevisions_Gamelets_GameletId",
                table: "GameletRevisions",
                column: "GameletId",
                principalTable: "Gamelets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Gamelets_Games_GameId",
                table: "Gamelets");

            migrationBuilder.DropForeignKey(
                name: "FK_GameletRevisions_Gamelets_GameletId",
                table: "GameletRevisions");

            migrationBuilder.DropTable(
                name: "ApiKeys");

            migrationBuilder.DropTable(
                name: "AudioAssets");

            migrationBuilder.DropTable(
                name: "Bookmarks");

            migrationBuilder.DropTable(
                name: "CommentLikes");

            migrationBuilder.DropTable(
                name: "DeletedAccounts");

            migrationBuilder.DropTable(
                name: "DiscussionSettings");

            migrationBuilder.DropTable(
                name: "Exhibitions");

            migrationBuilder.DropTable(
                name: "FeedCursors");

            migrationBuilder.DropTable(
                name: "GameAchievementUnlocks");

            migrationBuilder.DropTable(
                name: "GameDayPlayers");

            migrationBuilder.DropTable(
                name: "GameLaunches");

            migrationBuilder.DropTable(
                name: "GameletCompletions");

            migrationBuilder.DropTable(
                name: "GameletLaunches");

            migrationBuilder.DropTable(
                name: "GameLikes");

            migrationBuilder.DropTable(
                name: "GameLoadTimes");

            migrationBuilder.DropTable(
                name: "GameMediaRenditions");

            migrationBuilder.DropTable(
                name: "GamePlayDays");

            migrationBuilder.DropTable(
                name: "GamePlayGrants");

            migrationBuilder.DropTable(
                name: "GamePreferences");

            migrationBuilder.DropTable(
                name: "GameRoomMessages");

            migrationBuilder.DropTable(
                name: "GameRoomPlayers");

            migrationBuilder.DropTable(
                name: "GameSaveMutations");

            migrationBuilder.DropTable(
                name: "GameSaves");

            migrationBuilder.DropTable(
                name: "GameScores");

            migrationBuilder.DropTable(
                name: "GameShareInvitations");

            migrationBuilder.DropTable(
                name: "GameSocketTickets");

            migrationBuilder.DropTable(
                name: "GameUploads");

            migrationBuilder.DropTable(
                name: "HiddenProfiles");

            migrationBuilder.DropTable(
                name: "PlayerNames");

            migrationBuilder.DropTable(
                name: "PlayerRecentGames");

            migrationBuilder.DropTable(
                name: "ReleaseFiles");

            migrationBuilder.DropTable(
                name: "ReleaseGamelets");

            migrationBuilder.DropTable(
                name: "RetentionPolicies");

            migrationBuilder.DropTable(
                name: "UsageSettlements");

            migrationBuilder.DropTable(
                name: "WorkspaceDeliveryUsage");

            migrationBuilder.DropTable(
                name: "WorkspaceRetention");

            migrationBuilder.DropTable(
                name: "GameComments");

            migrationBuilder.DropTable(
                name: "GameMedia");

            migrationBuilder.DropTable(
                name: "GameBoards");

            migrationBuilder.DropTable(
                name: "GameRooms");

            migrationBuilder.DropTable(
                name: "GameReleases");

            migrationBuilder.DropTable(
                name: "Games");

            migrationBuilder.DropTable(
                name: "Gamelets");

            migrationBuilder.DropTable(
                name: "GameletRevisions");
        }
    }
}
