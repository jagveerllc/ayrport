using System;
using System.Collections.Generic;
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
                name: "AgentKeys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Prefix = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Scopes = table.Column<string[]>(type: "text[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentKeys", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AiCallDays",
                columns: table => new
                {
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Calls = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiCallDays", x => new { x.WorkspaceId, x.Day });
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
                name: "DownloadUsage",
                columns: table => new
                {
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Month = table.Column<DateOnly>(type: "date", nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DownloadUsage", x => new { x.WorkspaceId, x.Month });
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
                    WorkIds = table.Column<Guid[]>(type: "uuid[]", nullable: false, defaultValueSql: "'{}'"),
                    CoverId = table.Column<Guid>(type: "uuid", nullable: true),
                    Color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false, defaultValue: ""),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    HiddenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Exhibitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FeatureReceipts",
                columns: table => new
                {
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AppliedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeatureReceipts", x => x.RequestId);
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
                name: "Jams",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Theme = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    StartsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    VotingEndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Jams", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MediaCharges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Request = table.Column<string>(type: "text", nullable: false),
                    Person = table.Column<string>(type: "text", nullable: true),
                    Workspace = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Unconfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    CostMicros = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaCharges", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NamedPlayers",
                columns: table => new
                {
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NamedPlayers", x => x.Subject);
                });

            migrationBuilder.CreateTable(
                name: "NotificationReads",
                columns: table => new
                {
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationReads", x => new { x.Subject, x.ItemId });
                });

            migrationBuilder.CreateTable(
                name: "NotificationStates",
                columns: table => new
                {
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    SeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReadUpTo = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    MailedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Editing = table.Column<string[]>(type: "character varying(64)[]", nullable: false, defaultValueSql: "'{}'")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationStates", x => x.Subject);
                });

            migrationBuilder.CreateTable(
                name: "PlanEnds",
                columns: table => new
                {
                    Subject = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlanEnds", x => x.Subject);
                });

            migrationBuilder.CreateTable(
                name: "ProfileRelations",
                columns: table => new
                {
                    SourceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    TargetId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    MadeHere = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProfileRelations", x => new { x.SourceId, x.Kind, x.TargetId });
                });

            migrationBuilder.CreateTable(
                name: "Profiles",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Sub = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    TeamId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Handle = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    OldHandles = table.Column<List<string>>(type: "text[]", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Bio = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Links = table.Column<List<string>>(type: "text[]", nullable: false),
                    Picture = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Hidden = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Profiles", x => x.Id);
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
                name: "Works",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Suitability = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "general"),
                    ContentNotes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false, defaultValue: ""),
                    LiveSuitability = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "general"),
                    LiveContentNotes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false, defaultValue: ""),
                    SupportUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false, defaultValue: ""),
                    LiveSupportUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false, defaultValue: ""),
                    Color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false, defaultValue: ""),
                    LiveColor = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false, defaultValue: ""),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Slug = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Audience = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    IsPublished = table.Column<bool>(type: "boolean", nullable: false),
                    ActiveReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    HiddenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    IsFeatured = table.Column<bool>(type: "boolean", nullable: false),
                    CreatorProduct = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    CreatorSale = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    CreatorTips = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    CreatorPrice = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    MetadataRevision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Labels = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    Controls = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, defaultValue: ""),
                    InputDevices = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    Tags = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    MobileFriendly = table.Column<bool>(type: "boolean", nullable: false),
                    DisplayMode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "wide"),
                    FirstPublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LiveMetadataRevision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    LiveTitle = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, defaultValue: ""),
                    LiveDescription = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false, defaultValue: ""),
                    LiveLabels = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    LiveControls = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, defaultValue: ""),
                    LiveInputDevices = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    LiveTags = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    LiveNames = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    LiveMobileFriendly = table.Column<bool>(type: "boolean", nullable: false),
                    AchievementsJson = table.Column<string>(type: "text", nullable: true),
                    LiveAchievementsJson = table.Column<string>(type: "text", nullable: true),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Works", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceAddresses",
                columns: table => new
                {
                    Slug = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Subject = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceAddresses", x => x.Slug);
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceBlobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    Stored = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceBlobs", x => new { x.WorkspaceId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceRetention",
                columns: table => new
                {
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PublishingLostAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceRetention", x => x.WorkspaceId);
                });

            migrationBuilder.CreateTable(
                name: "SavedCollections",
                columns: table => new
                {
                    Owner = table.Column<string>(type: "text", nullable: false),
                    CollectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SavedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedCollections", x => new { x.Owner, x.CollectionId });
                    table.ForeignKey(
                        name: "FK_SavedCollections_Exhibitions_CollectionId",
                        column: x => x.CollectionId,
                        principalTable: "Exhibitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ArtifactTests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Revision = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseRevision = table.Column<long>(type: "bigint", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TicketHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SessionHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ServedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArtifactTests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArtifactTests_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Bookmarks",
                columns: table => new
                {
                    Owner = table.Column<string>(type: "text", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    SavedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Bookmarks", x => new { x.Owner, x.WorkId });
                    table.ForeignKey(
                        name: "FK_Bookmarks_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DiscussionSettings",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiscussionSettings", x => x.WorkId);
                    table.ForeignKey(
                        name: "FK_DiscussionSettings_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "JamEntries",
                columns: table => new
                {
                    JamId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EnteredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JamEntries", x => new { x.JamId, x.WorkId });
                    table.ForeignKey(
                        name: "FK_JamEntries_Jams_JamId",
                        column: x => x.JamId,
                        principalTable: "Jams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_JamEntries_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "text", nullable: false),
                    WorkspaceId = table.Column<string>(type: "text", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Operation = table.Column<string>(type: "text", nullable: false),
                    Model = table.Column<string>(type: "text", nullable: false),
                    Notice = table.Column<string>(type: "text", nullable: false),
                    Voice = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Language = table.Column<string>(type: "character varying(35)", maxLength: 35, nullable: true),
                    Pace = table.Column<double>(type: "double precision", nullable: true),
                    RightsApprovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AcceptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    TranscriptSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CandidateSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    State = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LeaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Dispatched = table.Column<bool>(type: "boolean", nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    Prompt = table.Column<string>(type: "text", nullable: true),
                    Source = table.Column<byte[]>(type: "bytea", nullable: true),
                    Mask = table.Column<byte[]>(type: "bytea", nullable: true),
                    Width = table.Column<int>(type: "integer", nullable: true),
                    Height = table.Column<int>(type: "integer", nullable: true),
                    Candidate = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaJobs_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PendingVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    PlanJson = table.Column<string>(type: "text", nullable: false),
                    Problem = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LinkHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    LinkEndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PendingVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PendingVersions_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PlayerRecentWorks",
                columns: table => new
                {
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastPlayedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Plays = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayerRecentWorks", x => new { x.Subject, x.WorkId });
                    table.ForeignKey(
                        name: "FK_PlayerRecentWorks_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseRevisions",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseRevisions", x => x.WorkId);
                    table.ForeignKey(
                        name: "FK_ReleaseRevisions_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RemixCopies",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Recipient = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    GrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Grantor = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    SourceWorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Credit = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TermsVersion = table.Column<string>(type: "text", nullable: false),
                    Terms = table.Column<string>(type: "text", nullable: false),
                    Components = table.Column<string[]>(type: "text[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RemixCopies", x => x.WorkId);
                    table.ForeignKey(
                        name: "FK_RemixCopies_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RemixGrants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceWorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Grantor = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Credit = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    TermsVersion = table.Column<string>(type: "text", nullable: false),
                    Terms = table.Column<string>(type: "text", nullable: false),
                    Digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Components = table.Column<string[]>(type: "text[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WithdrawnAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RemixGrants", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RemixGrants_Works_SourceWorkId",
                        column: x => x.SourceWorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SeenCards",
                columns: table => new
                {
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    CardId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    SeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeenCards", x => new { x.Subject, x.CardId });
                    table.ForeignKey(
                        name: "FK_SeenCards_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkAchievementUnlocks",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Preview = table.Column<bool>(type: "boolean", nullable: false),
                    SubjectHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Achievement = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    UnlockedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkAchievementUnlocks", x => new { x.WorkId, x.Preview, x.SubjectHash, x.Achievement });
                    table.ForeignKey(
                        name: "FK_WorkAchievementUnlocks_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkBoards",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_WorkBoards", x => new { x.WorkId, x.Board });
                    table.ForeignKey(
                        name: "FK_WorkBoards_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkComments",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_WorkComments", x => new { x.WorkId, x.Id });
                    table.CheckConstraint("CK_WorkComments_Parent", "(\"RootId\" IS NULL AND \"ReplyToId\" IS NULL) OR\n(\"RootId\" IS NOT NULL AND \"ReplyToId\" IS NOT NULL AND \"Id\" <> \"ReplyToId\" AND \"Id\" <> \"RootId\")");
                    table.CheckConstraint("CK_WorkComments_State", "\"State\" IN ('visible', 'hidden', 'withdrawn')");
                    table.ForeignKey(
                        name: "FK_WorkComments_WorkComments_WorkId_ReplyToId",
                        columns: x => new { x.WorkId, x.ReplyToId },
                        principalTable: "WorkComments",
                        principalColumns: new[] { "WorkId", "Id" });
                    table.ForeignKey(
                        name: "FK_WorkComments_WorkComments_WorkId_RootId",
                        columns: x => new { x.WorkId, x.RootId },
                        principalTable: "WorkComments",
                        principalColumns: new[] { "WorkId", "Id" });
                    table.ForeignKey(
                        name: "FK_WorkComments_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkDayPlayers",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    SubjectHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkDayPlayers", x => new { x.WorkId, x.Day, x.SubjectHash });
                    table.ForeignKey(
                        name: "FK_WorkDayPlayers_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkDraftFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    Stored = table.Column<bool>(type: "boolean", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkDraftFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkDraftFiles_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WorkDrafts",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    Bytes = table.Column<int>(type: "integer", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReleaseRevision = table.Column<long>(type: "bigint", nullable: true),
                    Revision = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkDrafts", x => x.WorkId);
                    table.ForeignKey(
                        name: "FK_WorkDrafts_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkErrors",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    File = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                    Line = table.Column<int>(type: "integer", nullable: false),
                    Column = table.Column<int>(type: "integer", nullable: false),
                    Plays = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkErrors", x => new { x.WorkId, x.Day, x.ReleaseId, x.File, x.Line, x.Column, x.Type });
                    table.ForeignKey(
                        name: "FK_WorkErrors_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkLaunches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApprovedNotice = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ContinueRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Preview = table.Column<bool>(type: "boolean", nullable: false),
                    TicketHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SessionHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    TicketExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SessionExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RedeemedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ServedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkLaunches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkLaunches_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkLikes",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkLikes", x => new { x.WorkId, x.Subject });
                    table.ForeignKey(
                        name: "FK_WorkLikes_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkMedia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: true),
                    CollectionId = table.Column<Guid>(type: "uuid", nullable: true),
                    PendingVersionId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_WorkMedia", x => x.Id);
                    table.CheckConstraint("CK_WorkMedia_Owner", "(\"WorkId\" IS NULL) <> (\"CollectionId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_WorkMedia_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WorkPlayDays",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Plays = table.Column<int>(type: "integer", nullable: false),
                    SignedInPlays = table.Column<int>(type: "integer", nullable: false),
                    Players = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkPlayDays", x => new { x.WorkId, x.Day });
                    table.ForeignKey(
                        name: "FK_WorkPlayDays_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkPlayGrants",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkPlayGrants", x => new { x.WorkId, x.Subject });
                    table.ForeignKey(
                        name: "FK_WorkPlayGrants_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkPlays",
                columns: table => new
                {
                    LaunchId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Source = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Device = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    LoadMilliseconds = table.Column<int>(type: "integer", nullable: true),
                    Seconds = table.Column<int>(type: "integer", nullable: true),
                    Errors = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkPlays", x => x.LaunchId);
                    table.ForeignKey(
                        name: "FK_WorkPlays_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkPreferences",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    DataJson = table.Column<string>(type: "json", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkPreferences", x => new { x.WorkId, x.Subject });
                    table.ForeignKey(
                        name: "FK_WorkPreferences_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkReleases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArtifactJson = table.Column<string>(type: "jsonb", nullable: true),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_WorkReleases", x => x.Id);
                    table.CheckConstraint("CK_WorkReleases_Declaration", "\"ArtifactJson\" IS NULL OR jsonb_typeof(\"ArtifactJson\") = 'object'");
                    table.ForeignKey(
                        name: "FK_WorkReleases_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkRooms",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Preview = table.Column<bool>(type: "boolean", nullable: false),
                    Creator = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkRooms", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkRooms_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkSaveMutations",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_WorkSaveMutations", x => new { x.WorkId, x.Subject, x.RequestKey });
                    table.ForeignKey(
                        name: "FK_WorkSaveMutations_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkSaves",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Slot = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DataJson = table.Column<string>(type: "json", nullable: false),
                    Revision = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkSaves", x => new { x.WorkId, x.Subject, x.Slot });
                    table.ForeignKey(
                        name: "FK_WorkSaves_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkShareInvitations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AccessExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    InvitedBySubject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    InvitedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AskedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RespondedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RespondedBySubject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkShareInvitations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkShareInvitations_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkUploads",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedBySubject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ArchiveBytes = table.Column<long>(type: "bigint", nullable: false),
                    ArchiveSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ArchivePath = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    ErrorCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ErrorFile = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ReleaseSchema = table.Column<int>(type: "integer", nullable: true),
                    Version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ArtifactsDeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReleaseCopiesPending = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkUploads", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkUploads_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceAssets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Rights = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Tags = table.Column<string[]>(type: "text[]", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Dependencies = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    BlobId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceAssets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkspaceAssets_WorkspaceBlobs_WorkspaceId_BlobId",
                        columns: x => new { x.WorkspaceId, x.BlobId },
                        principalTable: "WorkspaceBlobs",
                        principalColumns: new[] { "WorkspaceId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "JamVotes",
                columns: table => new
                {
                    JamId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    VotedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JamVotes", x => new { x.JamId, x.WorkId, x.Subject });
                    table.ForeignKey(
                        name: "FK_JamVotes_JamEntries_JamId_WorkId",
                        columns: x => new { x.JamId, x.WorkId },
                        principalTable: "JamEntries",
                        principalColumns: new[] { "JamId", "WorkId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkScores",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Preview = table.Column<bool>(type: "boolean", nullable: false),
                    Board = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    PlayerId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Score = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkScores", x => new { x.WorkId, x.Preview, x.Board, x.Subject });
                    table.ForeignKey(
                        name: "FK_WorkScores_WorkBoards_WorkId_Board",
                        columns: x => new { x.WorkId, x.Board },
                        principalTable: "WorkBoards",
                        principalColumns: new[] { "WorkId", "Board" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_WorkScores_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CommentLikes",
                columns: table => new
                {
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    CommentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommentLikes", x => new { x.WorkId, x.CommentId, x.Subject });
                    table.ForeignKey(
                        name: "FK_CommentLikes_WorkComments_WorkId_CommentId",
                        columns: x => new { x.WorkId, x.CommentId },
                        principalTable: "WorkComments",
                        principalColumns: new[] { "WorkId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkMediaRenditions",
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
                    table.PrimaryKey("PK_WorkMediaRenditions", x => new { x.MediaId, x.Name });
                    table.ForeignKey(
                        name: "FK_WorkMediaRenditions_WorkMedia_MediaId",
                        column: x => x.MediaId,
                        principalTable: "WorkMedia",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProjectSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseRevision = table.Column<long>(type: "bigint", nullable: false),
                    BaseReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    Content = table.Column<string>(type: "text", nullable: false),
                    Bytes = table.Column<int>(type: "integer", nullable: false),
                    Compiler = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    InputSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OutputSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectSources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectSources_WorkReleases_ReleaseId",
                        column: x => x.ReleaseId,
                        principalTable: "WorkReleases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ProjectSources_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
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
                        name: "FK_ReleaseFiles_WorkReleases_ReleaseId",
                        column: x => x.ReleaseId,
                        principalTable: "WorkReleases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReleasePreviews",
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
                    Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    RouteId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleasePreviews", x => new { x.ReleaseId, x.Slug });
                    table.ForeignKey(
                        name: "FK_ReleasePreviews_WorkReleases_ReleaseId",
                        column: x => x.ReleaseId,
                        principalTable: "WorkReleases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkRoomMessages",
                columns: table => new
                {
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    PlayerId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    RequestId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DataJson = table.Column<string>(type: "json", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkRoomMessages", x => new { x.RoomId, x.Sequence });
                    table.ForeignKey(
                        name: "FK_WorkRoomMessages_WorkRooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "WorkRooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkRoomPlayers",
                columns: table => new
                {
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    SeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkRoomPlayers", x => new { x.RoomId, x.Subject });
                    table.ForeignKey(
                        name: "FK_WorkRoomPlayers_WorkRooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "WorkRooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkSocketTickets",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Preview = table.Column<bool>(type: "boolean", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkSocketTickets", x => x.Hash);
                    table.ForeignKey(
                        name: "FK_WorkSocketTickets_WorkRooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "WorkRooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaAssetOrigins",
                columns: table => new
                {
                    MediaId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaAssetOrigins", x => new { x.MediaId, x.VersionId });
                    table.ForeignKey(
                        name: "FK_MediaAssetOrigins_WorkMedia_MediaId",
                        column: x => x.MediaId,
                        principalTable: "WorkMedia",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MediaAssetOrigins_WorkspaceAssets_VersionId",
                        column: x => x.VersionId,
                        principalTable: "WorkspaceAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProjectSourceFiles",
                columns: table => new
                {
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectSourceFiles", x => new { x.SourceId, x.FileId });
                    table.ForeignKey(
                        name: "FK_ProjectSourceFiles_ProjectSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "ProjectSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ProjectSourceFiles_WorkDraftFiles_FileId",
                        column: x => x.FileId,
                        principalTable: "WorkDraftFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PreviewCompletions",
                columns: table => new
                {
                    PreviewId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    RevisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PreviewCompletions", x => new { x.Subject, x.PreviewId });
                });

            migrationBuilder.CreateTable(
                name: "PreviewLaunches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreviewId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ApprovedNotice = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PreviewLaunches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PreviewRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PreviewId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_PreviewRevisions", x => x.Id);
                    table.UniqueConstraint("AK_PreviewRevisions_PreviewId_Id", x => new { x.PreviewId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "Previews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Slug = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Slot = table.Column<int>(type: "integer", nullable: false),
                    ActiveRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    StateToken = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Previews", x => x.Id);
                    table.CheckConstraint("CK_Previews_Slot", "\"Slot\" BETWEEN 1 AND 20");
                    table.ForeignKey(
                        name: "FK_Previews_PreviewRevisions_Id_ActiveRevisionId",
                        columns: x => new { x.Id, x.ActiveRevisionId },
                        principalTable: "PreviewRevisions",
                        principalColumns: new[] { "PreviewId", "Id" });
                    table.ForeignKey(
                        name: "FK_Previews_Works_WorkId",
                        column: x => x.WorkId,
                        principalTable: "Works",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AgentKeys_ExpiresAt",
                table: "AgentKeys",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_AgentKeys_Hash",
                table: "AgentKeys",
                column: "Hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AgentKeys_Subject",
                table: "AgentKeys",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_AgentKeys_WorkspaceId_Subject",
                table: "AgentKeys",
                columns: new[] { "WorkspaceId", "Subject" });

            migrationBuilder.CreateIndex(
                name: "IX_ArtifactTests_ExpiresAt",
                table: "ArtifactTests",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_ArtifactTests_WorkId",
                table: "ArtifactTests",
                column: "WorkId");

            migrationBuilder.CreateIndex(
                name: "IX_Bookmarks_WorkId",
                table: "Bookmarks",
                column: "WorkId");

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
                name: "IX_JamEntries_JamId_WorkspaceId",
                table: "JamEntries",
                columns: new[] { "JamId", "WorkspaceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JamEntries_WorkId",
                table: "JamEntries",
                column: "WorkId");

            migrationBuilder.CreateIndex(
                name: "IX_JamVotes_Subject",
                table: "JamVotes",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_MediaAssetOrigins_VersionId",
                table: "MediaAssetOrigins",
                column: "VersionId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaCharges_CreatedAt",
                table: "MediaCharges",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_MediaCharges_Request",
                table: "MediaCharges",
                column: "Request",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaCharges_Until",
                table: "MediaCharges",
                column: "Until");

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_ExpiresAt",
                table: "MediaJobs",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_State_CreatedAt",
                table: "MediaJobs",
                columns: new[] { "State", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_Subject_WorkId_CreatedAt",
                table: "MediaJobs",
                columns: new[] { "Subject", "WorkId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_WorkId",
                table: "MediaJobs",
                column: "WorkId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_WorkspaceId_Bytes",
                table: "MediaJobs",
                columns: new[] { "WorkspaceId", "Bytes" });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationStates_Editing",
                table: "NotificationStates",
                column: "Editing")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "IX_PendingVersions_ExpiresAt",
                table: "PendingVersions",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_PendingVersions_LinkHash",
                table: "PendingVersions",
                column: "LinkHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PendingVersions_WorkId",
                table: "PendingVersions",
                column: "WorkId");

            migrationBuilder.CreateIndex(
                name: "IX_PlanEnds_At",
                table: "PlanEnds",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_PlayerRecentWorks_LastPlayedAt",
                table: "PlayerRecentWorks",
                column: "LastPlayedAt");

            migrationBuilder.CreateIndex(
                name: "IX_PlayerRecentWorks_Subject_LastPlayedAt",
                table: "PlayerRecentWorks",
                columns: new[] { "Subject", "LastPlayedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PlayerRecentWorks_WorkId",
                table: "PlayerRecentWorks",
                column: "WorkId");

            migrationBuilder.CreateIndex(
                name: "IX_PreviewCompletions_PreviewId",
                table: "PreviewCompletions",
                column: "PreviewId");

            migrationBuilder.CreateIndex(
                name: "IX_PreviewCompletions_WorkId_Subject",
                table: "PreviewCompletions",
                columns: new[] { "WorkId", "Subject" });

            migrationBuilder.CreateIndex(
                name: "IX_PreviewLaunches_ExpiresAt",
                table: "PreviewLaunches",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_PreviewLaunches_RevisionId",
                table: "PreviewLaunches",
                column: "RevisionId");

            migrationBuilder.CreateIndex(
                name: "IX_PreviewLaunches_Subject",
                table: "PreviewLaunches",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_PreviewRevisions_PreviewId_CreatedAt",
                table: "PreviewRevisions",
                columns: new[] { "PreviewId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Previews_Id_ActiveRevisionId",
                table: "Previews",
                columns: new[] { "Id", "ActiveRevisionId" });

            migrationBuilder.CreateIndex(
                name: "IX_Previews_WorkId_Slot",
                table: "Previews",
                columns: new[] { "WorkId", "Slot" },
                unique: true,
                filter: "\"RetiredAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Previews_WorkId_Slug",
                table: "Previews",
                columns: new[] { "WorkId", "Slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProfileRelations_TargetId_Kind",
                table: "ProfileRelations",
                columns: new[] { "TargetId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_Profiles_Handle",
                table: "Profiles",
                column: "Handle");

            migrationBuilder.CreateIndex(
                name: "IX_Profiles_Picture",
                table: "Profiles",
                column: "Picture");

            migrationBuilder.CreateIndex(
                name: "IX_Profiles_Sub",
                table: "Profiles",
                column: "Sub");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSourceFiles_FileId",
                table: "ProjectSourceFiles",
                column: "FileId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSources_ExpiresAt",
                table: "ProjectSources",
                column: "ExpiresAt",
                filter: "\"ExpiresAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSources_ReleaseId",
                table: "ProjectSources",
                column: "ReleaseId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSources_WorkId_Revision_ReleaseRevision",
                table: "ProjectSources",
                columns: new[] { "WorkId", "Revision", "ReleaseRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RemixCopies_Recipient_RequestId",
                table: "RemixCopies",
                columns: new[] { "Recipient", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RemixCopies_SourceWorkId_ReleaseId",
                table: "RemixCopies",
                columns: new[] { "SourceWorkId", "ReleaseId" });

            migrationBuilder.CreateIndex(
                name: "IX_RemixGrants_CreatedAt",
                table: "RemixGrants",
                column: "CreatedAt",
                filter: "\"WithdrawnAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_RemixGrants_SourceWorkId",
                table: "RemixGrants",
                column: "SourceWorkId",
                unique: true,
                filter: "\"WithdrawnAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SavedCollections_CollectionId",
                table: "SavedCollections",
                column: "CollectionId");

            migrationBuilder.CreateIndex(
                name: "IX_SeenCards_SeenAt",
                table: "SeenCards",
                column: "SeenAt");

            migrationBuilder.CreateIndex(
                name: "IX_SeenCards_WorkId",
                table: "SeenCards",
                column: "WorkId");

            migrationBuilder.CreateIndex(
                name: "IX_UsageSettlements_DueAt",
                table: "UsageSettlements",
                column: "DueAt");

            migrationBuilder.CreateIndex(
                name: "IX_WorkAchievementUnlocks_SubjectHash",
                table: "WorkAchievementUnlocks",
                column: "SubjectHash");

            migrationBuilder.CreateIndex(
                name: "IX_WorkComments_AuthorSubject_CreatedAt",
                table: "WorkComments",
                columns: new[] { "AuthorSubject", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkComments_CreatedAt",
                table: "WorkComments",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_WorkComments_Id",
                table: "WorkComments",
                column: "Id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkComments_WorkId_AuthorSubject_ClientRequestId",
                table: "WorkComments",
                columns: new[] { "WorkId", "AuthorSubject", "ClientRequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkComments_WorkId_ReplyToId",
                table: "WorkComments",
                columns: new[] { "WorkId", "ReplyToId" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkComments_WorkId_RootId_CreatedAt_Id",
                table: "WorkComments",
                columns: new[] { "WorkId", "RootId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkComments_WorkId_State",
                table: "WorkComments",
                columns: new[] { "WorkId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkDayPlayers_Day",
                table: "WorkDayPlayers",
                column: "Day");

            migrationBuilder.CreateIndex(
                name: "IX_WorkDayPlayers_SubjectHash",
                table: "WorkDayPlayers",
                column: "SubjectHash");

            migrationBuilder.CreateIndex(
                name: "IX_WorkDraftFiles_ExpiresAt",
                table: "WorkDraftFiles",
                column: "ExpiresAt",
                filter: "\"ExpiresAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkDraftFiles_WorkId_Sha256",
                table: "WorkDraftFiles",
                columns: new[] { "WorkId", "Sha256" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkErrors_Day",
                table: "WorkErrors",
                column: "Day");

            migrationBuilder.CreateIndex(
                name: "IX_WorkLaunches_SessionExpiresAt",
                table: "WorkLaunches",
                column: "SessionExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_WorkLaunches_SessionHash",
                table: "WorkLaunches",
                column: "SessionHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkLaunches_TicketHash",
                table: "WorkLaunches",
                column: "TicketHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkLaunches_WorkId",
                table: "WorkLaunches",
                column: "WorkId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkLikes_Subject",
                table: "WorkLikes",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_WorkMedia_CollectionId",
                table: "WorkMedia",
                column: "CollectionId",
                filter: "\"CollectionId\" IS NOT NULL AND \"DeletedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkMedia_DeletedAt",
                table: "WorkMedia",
                column: "DeletedAt",
                filter: "\"DeletedAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkMedia_Live",
                table: "WorkMedia",
                column: "WorkId",
                filter: "\"IsLive\"");

            migrationBuilder.CreateIndex(
                name: "IX_WorkMedia_PendingVersionId",
                table: "WorkMedia",
                column: "PendingVersionId",
                filter: "\"PendingVersionId\" IS NOT NULL AND \"DeletedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkMedia_Status_CreatedAt",
                table: "WorkMedia",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkMedia_WorkId_Kind_Position",
                table: "WorkMedia",
                columns: new[] { "WorkId", "Kind", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkPlayGrants_Id",
                table: "WorkPlayGrants",
                column: "Id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkPlayGrants_Subject",
                table: "WorkPlayGrants",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_WorkPlays_Day",
                table: "WorkPlays",
                column: "Day");

            migrationBuilder.CreateIndex(
                name: "IX_WorkPlays_WorkId_Day",
                table: "WorkPlays",
                columns: new[] { "WorkId", "Day" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkReleases_ArtifactJson",
                table: "WorkReleases",
                column: "ArtifactJson",
                filter: "\"ArtifactJson\" IS NOT NULL")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "jsonb_path_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkReleases_InactiveSince",
                table: "WorkReleases",
                column: "InactiveSince",
                filter: "\"IsValidated\" AND \"InactiveSince\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkReleases_WorkId_CreatedAt",
                table: "WorkReleases",
                columns: new[] { "WorkId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkRoomMessages_PlayerId",
                table: "WorkRoomMessages",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkRoomMessages_RoomId_PlayerId_RequestId",
                table: "WorkRoomMessages",
                columns: new[] { "RoomId", "PlayerId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkRoomPlayers_Subject",
                table: "WorkRoomPlayers",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_WorkRooms_WorkId_Preview_ExpiresAt",
                table: "WorkRooms",
                columns: new[] { "WorkId", "Preview", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Works_Audience_IsPublished",
                table: "Works",
                columns: new[] { "Audience", "IsPublished" });

            migrationBuilder.CreateIndex(
                name: "IX_Works_FirstPublishedAt_Id",
                table: "Works",
                columns: new[] { "FirstPublishedAt", "Id" },
                filter: "\"IsPublished\" AND \"Audience\" = 'Public' AND \"RetiredAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Works_PublicCatalog",
                table: "Works",
                columns: new[] { "UpdatedAt", "Id" },
                descending: new bool[0],
                filter: "\"IsPublished\" AND \"Audience\" = 'Public' AND \"RetiredAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Works_Slug",
                table: "Works",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Works_WorkspaceId_UpdatedAt",
                table: "Works",
                columns: new[] { "WorkspaceId", "UpdatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkSaveMutations_CreatedAt",
                table: "WorkSaveMutations",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_WorkSaves_Subject",
                table: "WorkSaves",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_WorkScores_Subject",
                table: "WorkScores",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_WorkScores_WorkId_Board",
                table: "WorkScores",
                columns: new[] { "WorkId", "Board" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkScores_WorkId_Preview_Board_Score",
                table: "WorkScores",
                columns: new[] { "WorkId", "Preview", "Board", "Score" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkShareInvitations_Email_WorkId",
                table: "WorkShareInvitations",
                columns: new[] { "Email", "WorkId" },
                unique: true,
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_WorkShareInvitations_TokenHash",
                table: "WorkShareInvitations",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkShareInvitations_WorkId_Status",
                table: "WorkShareInvitations",
                columns: new[] { "WorkId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkSocketTickets_ExpiresAt",
                table: "WorkSocketTickets",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_WorkSocketTickets_RoomId",
                table: "WorkSocketTickets",
                column: "RoomId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceAddresses_Subject",
                table: "WorkspaceAddresses",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceAddresses_WorkspaceId",
                table: "WorkspaceAddresses",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceAssets_ExpiresAt",
                table: "WorkspaceAssets",
                column: "ExpiresAt",
                filter: "\"ExpiresAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceAssets_WorkspaceId_AssetId_Version",
                table: "WorkspaceAssets",
                columns: new[] { "WorkspaceId", "AssetId", "Version" },
                unique: true,
                filter: "\"ExpiresAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceAssets_WorkspaceId_BlobId",
                table: "WorkspaceAssets",
                columns: new[] { "WorkspaceId", "BlobId" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceBlobs_WorkspaceId_Sha256",
                table: "WorkspaceBlobs",
                columns: new[] { "WorkspaceId", "Sha256" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkUploads_ArtifactsPending",
                table: "WorkUploads",
                column: "FinishedAt",
                filter: "\"ArtifactsDeletedAt\" IS NULL AND \"FinishedAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkUploads_CreatedBySubject_FinishedAt",
                table: "WorkUploads",
                columns: new[] { "CreatedBySubject", "FinishedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkUploads_ReleaseCopiesPending",
                table: "WorkUploads",
                column: "Id",
                filter: "\"ReleaseCopiesPending\"");

            migrationBuilder.CreateIndex(
                name: "IX_WorkUploads_Status_CreatedAt",
                table: "WorkUploads",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkUploads_WorkId_CreatedAt",
                table: "WorkUploads",
                columns: new[] { "WorkId", "CreatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_PreviewCompletions_Previews_PreviewId",
                table: "PreviewCompletions",
                column: "PreviewId",
                principalTable: "Previews",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_PreviewLaunches_PreviewRevisions_RevisionId",
                table: "PreviewLaunches",
                column: "RevisionId",
                principalTable: "PreviewRevisions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_PreviewRevisions_Previews_PreviewId",
                table: "PreviewRevisions",
                column: "PreviewId",
                principalTable: "Previews",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // What EF Core has no model of: leases, limits and receipts.
            migrationBuilder.Sql("""
                CREATE TABLE "ProcessingLeases" (
                    "Resource" text PRIMARY KEY,
                    "Owner" uuid NOT NULL,
                    "ExpiresAt" timestamptz NOT NULL
                );
                CREATE INDEX "IX_ProcessingLeases_ExpiresAt" ON "ProcessingLeases" ("ExpiresAt");

                CREATE TABLE "WithdrawnPostLimits" (
                    "RateKey" text NOT NULL,
                    "CreatedAt" timestamptz NOT NULL
                );
                CREATE INDEX "IX_WithdrawnPostLimits_RateKey" ON "WithdrawnPostLimits" ("RateKey");
                CREATE INDEX "IX_WithdrawnPostLimits_CreatedAt" ON "WithdrawnPostLimits" ("CreatedAt");

                CREATE TABLE "StudioCreations" (
                    "Key" varchar(64) PRIMARY KEY,
                    "Request" varchar(64) NOT NULL,
                    "WorkId" uuid NOT NULL UNIQUE REFERENCES "Works" ("Id") ON DELETE CASCADE
                );
                """);

            // Accounts hears of a title that can't be bought any more, from whatever took it off sale.
            migrationBuilder.Sql("""
                CREATE TABLE "CreatorWithdrawals" (
                    "Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                    "Product" varchar(128) NOT NULL,
                    "Title" uuid NOT NULL,
                    "Release" uuid NOT NULL,
                    "Ready" timestamptz NOT NULL DEFAULT now()
                );
                CREATE INDEX "IX_CreatorWithdrawals_Ready" ON "CreatorWithdrawals" ("Ready");
                CREATE INDEX "IX_CreatorWithdrawals_Title" ON "CreatorWithdrawals" ("Title");

                CREATE FUNCTION ayrport_withdraw_listing() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    INSERT INTO "CreatorWithdrawals" ("Product", "Title", "Release")
                    VALUES (OLD."CreatorProduct", OLD."Id", OLD."ActiveReleaseId");
                    RETURN NEW;
                END $$;
                CREATE TRIGGER "WithdrawCreatorListing" AFTER UPDATE ON "Works"
                FOR EACH ROW WHEN (OLD."CreatorProduct" IS NOT NULL AND OLD."ActiveReleaseId" IS NOT NULL
                    AND OLD."IsPublished" AND OLD."Audience" = 'Public'
                    AND OLD."HiddenAt" IS NULL AND OLD."RetiredAt" IS NULL
                    AND (NOT NEW."IsPublished" OR NEW."Audience" <> 'Public'
                        OR NEW."ActiveReleaseId" IS DISTINCT FROM OLD."ActiveReleaseId"
                        OR NEW."LiveTitle" <> OLD."LiveTitle" OR NEW."HiddenAt" IS NOT NULL
                        OR NEW."LiveSuitability" IS DISTINCT FROM OLD."LiveSuitability"
                        OR (OLD."CreatorSale" AND NOT NEW."CreatorSale")
                        OR (OLD."CreatorTips" AND NOT NEW."CreatorTips")
                        OR NEW."RetiredAt" IS NOT NULL))
                EXECUTE FUNCTION ayrport_withdraw_listing();
                """);

            // Counts the changes to a title's validated releases, whoever makes them, so that a draft knows when it is behind.
            migrationBuilder.Sql("""
                CREATE FUNCTION ayrport_advance_release_revision() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    title_id uuid := CASE WHEN TG_OP = 'DELETE' THEN OLD."WorkId" ELSE NEW."WorkId" END;
                BEGIN
                    IF TG_OP = 'UPDATE' AND OLD."IsValidated" = NEW."IsValidated" THEN RETURN NULL; END IF;
                    PERFORM 1 FROM "Works" WHERE "Id" = title_id FOR NO KEY UPDATE;
                    IF FOUND THEN
                        INSERT INTO "ReleaseRevisions" ("WorkId", "Revision") VALUES (title_id, 1)
                        ON CONFLICT ("WorkId") DO UPDATE SET "Revision" = "ReleaseRevisions"."Revision" + 1;
                    END IF;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER "AdvanceReleaseRevision" AFTER INSERT OR DELETE OR UPDATE OF "IsValidated"
                ON "WorkReleases" FOR EACH ROW EXECUTE FUNCTION ayrport_advance_release_revision();
                """);

            // A release takes over the project source that was reserved for its upload. A failed upload gives it up.
            migrationBuilder.Sql("""
                CREATE FUNCTION ayrport_bind_project_source() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NOT NEW."IsValidated" THEN
                        DELETE FROM "ProjectSources" WHERE "ReleaseId" = NEW."Id";
                    ELSIF TG_OP = 'INSERT' THEN
                        UPDATE "ProjectSources" SET "ReleaseId" = NEW."Id"
                        WHERE "Id" = NEW."Id" AND "WorkId" = NEW."WorkId" AND "OutputSha256" = NEW."Sha256"
                            AND "ExpiresAt" IS NULL AND "ReleaseId" IS NULL;
                        IF NOT FOUND AND EXISTS (SELECT 1 FROM "ProjectSources" WHERE "Id" = NEW."Id") THEN
                            RAISE EXCEPTION 'Project reservation does not match the verified output';
                        END IF;
                    END IF;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER "BindProjectSource" AFTER INSERT OR UPDATE OF "IsValidated"
                ON "WorkReleases" FOR EACH ROW EXECUTE FUNCTION ayrport_bind_project_source();

                CREATE FUNCTION ayrport_release_project_reservation() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    DELETE FROM "ProjectSources" WHERE "Id" = NEW."Id" AND "ReleaseId" IS NULL;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER "ReleaseProjectReservation" AFTER UPDATE OF "Status" ON "WorkUploads"
                FOR EACH ROW WHEN (NEW."Status" = 'Failed') EXECUTE FUNCTION ayrport_release_project_reservation();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new NotSupportedException("Before the first migration there is no database. Delete it instead.");
    }
}
