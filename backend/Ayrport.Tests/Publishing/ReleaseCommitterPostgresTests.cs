using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Format;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ayrport.Tests.Publishing;

/// <summary>
/// How a checked file becomes a version (<see cref="ReleaseCommitter"/>): of the title that has its id, or of a new one, within the
/// plan's limits, and never in place of another version.
/// </summary>
public sealed class ReleaseCommitterPostgresTests
{
    private static readonly Guid Boat = Guid.NewGuid(), Kite = Guid.NewGuid();

    [PostgresFact]
    public async Task A_new_id_makes_a_private_title_and_a_known_one_a_version_of_it()
    {
        await using var studio = await Studio.CreateAsync();

        var first = await studio.AddAsync(CheckedFiles.Work(Boat, "1.0.0", "Paper boat", files: ("game.js", [1, 2])));

        Assert.Equal((WorkUploadStatus.Ready, (Guid?)first.Id), (first.Status, first.ReleaseId));
        var title = await studio.TitleAsync(first);
        Assert.Equal((Boat, "Paper boat", "paper-boat", "What it is.", "en"),
            (title.FileId, title.Title, title.Slug, title.Description, title.Language));
        Assert.Equal((WorkAudience.Private, false, (Guid?)null, (DateTimeOffset?)null),
            (title.Audience, title.IsPublished, title.ActiveReleaseId, title.FirstPublishedAt));
        var release = await studio.ReleaseAsync(first);
        Assert.True(release is { IsValidated: true, InactiveSince: not null, Version: "1.0.0", SourceBytes: 0 });
        Assert.Equal(first.ArchiveSha256, release.Sha256);
        Assert.DoesNotContain("\"files\"", release.ContentsJson);
        await using var db = studio.Open();
        Assert.Equal([("cover.png", "image/png", 3L), ("game.js", "text/plain", 2L), ("index.html", "text/html", AyrBuilder.Page.Length)],
            (await db.ReleaseFiles.Where(f => f.ReleaseId == first.Id).OrderBy(f => f.Path).ToListAsync())
                .Select(f => (f.Path, f.Type, f.Bytes)));

        // Until people get a version, the newest one says what the title is. Its address stays.
        var second = await studio.AddAsync(CheckedFiles.Work(Boat, "1.1.0", "Paper ship"));
        title = await studio.TitleAsync(second);
        Assert.Equal((first.WorkId, "Paper ship", "paper-boat"), ((Guid?)title.Id, title.Title, title.Slug));

        await db.Works.Where(g => g.Id == title.Id).ExecuteUpdateAsync(set => set.SetProperty(g => g.ActiveReleaseId, second.Id));
        var third = await studio.AddAsync(CheckedFiles.Work(Boat, "2.0.0", "Paper fleet"));
        title = await studio.TitleAsync(third);
        Assert.Equal(("Paper ship", (Guid?)second.Id), (title.Title, title.ActiveReleaseId));

        // The same name for another work, and the same id in another workspace.
        Assert.Equal("paper-boat-2", (await studio.TitleAsync(await studio.AddAsync(CheckedFiles.Work(Kite, title: "Paper boat")))).Slug);
        var elsewhere = await studio.AddAsync(CheckedFiles.Work(Boat), workspace: Studio.Other);
        Assert.NotEqual(first.WorkId, elsewhere.WorkId);
        Assert.Equal(Studio.Other, (await studio.TitleAsync(elsewhere)).WorkspaceId);
    }

    [PostgresFact]
    public async Task A_version_is_there_already_with_the_same_content_and_refused_with_other_content()
    {
        await using var studio = await Studio.CreateAsync();
        var file = CheckedFiles.Work(Boat, source: "the project"u8.ToArray());
        var other = CheckedFiles.Work(Boat, files: ("more.txt", [1]));
        var first = await studio.AddAsync(file);

        // What people download has no source part, and is the same version.
        var folder = Directory.CreateTempSubdirectory("ayrport-commit-").FullName;
        var download = await File.ReadAllBytesAsync((await CheckedFiles.TakeAsync(folder, file)).Package);
        Directory.Delete(folder, recursive: true);
        foreach (var same in new[] { file, download })
        {
            var again = await studio.AddAsync(same);
            Assert.Equal((WorkUploadStatus.Ready, (Guid?)first.Id, first.WorkId), (again.Status, again.ReleaseId, again.WorkId));
        }
        var refused = await studio.AddAsync(other);
        Assert.Equal((WorkUploadStatus.Failed, PackageRejections.VersionExists, "1.0.0", (Guid?)null),
            (refused.Status, refused.ErrorCode, refused.ErrorPlace, refused.ReleaseId));

        // People may have the deleted one, so its number stays taken, and only the same content can come back.
        await using var db = studio.Open();
        Assert.Equal(1, await db.WorkReleases.CountAsync());
        var deleted = await db.WorkReleases.SingleAsync();
        deleted.Invalidate();
        await db.SaveChangesAsync();
        Assert.Equal(PackageRejections.VersionExists, (await studio.AddAsync(other)).ErrorCode);
        var back = await studio.AddAsync(file);
        Assert.Equal((WorkUploadStatus.Ready, (Guid?)back.Id, first.WorkId), (back.Status, back.ReleaseId, back.WorkId));
    }

    [PostgresTheory, InlineData(true), InlineData(false)]
    public async Task Files_with_the_same_new_id_at_once_make_one_title(bool sameVersion)
    {
        await using var studio = await Studio.CreateAsync(titles: 1);

        var uploads = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(n => studio.AddAsync(CheckedFiles.Work(Boat, sameVersion ? "1.0.0" : $"1.{n}.0"))));

        Assert.All(uploads, upload => Assert.Equal(WorkUploadStatus.Ready, upload.Status));
        Assert.Single(uploads.Select(upload => upload.WorkId).Distinct());
        await using var db = studio.Open();
        Assert.Equal(1, await db.Works.CountAsync());
        Assert.Equal(sameVersion ? 1 : 4, await db.WorkReleases.CountAsync());
    }

    [PostgresFact]
    public async Task The_plans_limit_of_titles_holds_for_new_ids_only()
    {
        await using var studio = await Studio.CreateAsync(titles: 2);
        var first = await studio.AddAsync(CheckedFiles.Work(Boat));

        // Two at once, and room for one.
        var both = await Task.WhenAll(studio.AddAsync(CheckedFiles.Work(Kite)), studio.AddAsync(CheckedFiles.Work(Guid.NewGuid())));

        Assert.Single(both, upload => upload.Status == WorkUploadStatus.Ready);
        var refused = Assert.Single(both, upload => upload.Status == WorkUploadStatus.Failed);
        Assert.Equal((PackageRejections.TitleLimit, (Guid?)null), (refused.ErrorCode, refused.WorkId));
        await using var db = studio.Open();
        Assert.Equal(2, await db.Works.CountAsync());
        Assert.Equal(WorkUploadStatus.Ready, (await studio.AddAsync(CheckedFiles.Work(Boat, "2.0.0"))).Status);

        // A deleted title doesn't count, and gives the id back.
        await db.Works.Where(g => g.Id == first.WorkId).ExecuteUpdateAsync(set => set.SetProperty(g => g.RetiredAt, DateTimeOffset.UtcNow));
        var again = await studio.AddAsync(CheckedFiles.Work(Boat));
        Assert.Equal(WorkUploadStatus.Ready, again.Status);
        Assert.NotEqual(first.WorkId, again.WorkId);
    }

    [PostgresFact]
    public async Task A_file_for_a_certain_title_has_to_be_one_of_that_title()
    {
        await using var studio = await Studio.CreateAsync();
        var boat = (await studio.AddAsync(CheckedFiles.Work(Boat))).WorkId!.Value;
        var made = await studio.AddTitleAsync("Made in Studio");

        Assert.Equal(PackageRejections.OtherWork, (await studio.AddAsync(CheckedFiles.Work(Kite), boat)).ErrorCode);
        // It has no id yet, and this one belongs to another title.
        Assert.Equal(PackageRejections.OtherWork, (await studio.AddAsync(CheckedFiles.Work(Boat, "2.0.0"), made)).ErrorCode);
        // The first file gives it one, for good.
        var first = await studio.AddAsync(CheckedFiles.Work(Kite), made);
        Assert.Equal((WorkUploadStatus.Ready, (Guid?)made), (first.Status, first.WorkId));
        Assert.Equal(Kite, (await studio.TitleAsync(first)).FileId);
        Assert.Equal(PackageRejections.OtherWork, (await studio.AddAsync(CheckedFiles.Work(Guid.NewGuid()), made)).ErrorCode);
        Assert.Equal(PackageRejections.WorkRetired,
            (await studio.AddAsync(CheckedFiles.Work(Boat, "2.0.0"), boat, Studio.Other)).ErrorCode);
        await using var db = studio.Open();
        Assert.Equal((2, 2), (await db.Works.CountAsync(), await db.WorkReleases.CountAsync()));
    }

    [PostgresTheory, InlineData(true), InlineData(false)]
    public async Task A_title_that_a_moderator_hid_takes_no_version(bool named)
    {
        await using var studio = await Studio.CreateAsync();
        var work = (await studio.AddAsync(CheckedFiles.Work(Boat))).WorkId;
        await using var db = studio.Open();
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));

        var refused = await studio.AddAsync(CheckedFiles.Work(Boat, "2.0.0"), named ? work : null);

        Assert.Equal((WorkUploadStatus.Failed, PackageRejections.WorkRetired), (refused.Status, refused.ErrorCode));
        Assert.Equal((1, 1), (await db.Works.CountAsync(), await db.WorkReleases.CountAsync()));
    }

    [PostgresFact]
    public async Task The_draft_that_was_packed_goes_on_from_its_version_unless_somebody_changed_it_meanwhile()
    {
        await using var studio = await Studio.CreateAsync();
        var work = await studio.AddTitleAsync("A boat");
        await using var db = studio.Open();
        async Task<Guid> SaveAsync(long counter)
        {
            var draft = new WorkDraftRecord
            {
                WorkId = work, Revision = Guid.NewGuid(), Content = "{}", Bytes = 2, ReleaseRevision = counter, UpdatedAt = DateTimeOffset.UtcNow
            };
            await db.WorkDrafts.ExecuteDeleteAsync();
            db.ChangeTracker.Clear();
            db.WorkDrafts.Add(draft);
            await db.SaveChangesAsync();
            return draft.Revision;
        }
        async Task<(Guid?, long?)> DraftAsync()
        {
            var draft = await db.WorkDrafts.AsNoTracking().SingleAsync();
            return (draft.ReleaseId, draft.ReleaseRevision);
        }

        var packed = await SaveAsync(0);
        var first = await studio.AddAsync(CheckedFiles.Work(Boat), work, draft: packed);
        Assert.Equal((WorkUploadStatus.Ready, (first.Id, 1)), (first.Status, await DraftAsync()));
        // The same file again is the same version, which moves nothing.
        await studio.AddAsync(CheckedFiles.Work(Boat), work, draft: packed);
        Assert.Equal((first.Id, 1), await DraftAsync());

        await SaveAsync(1);
        await studio.AddAsync(CheckedFiles.Work(Boat, "2.0.0"), work, draft: packed);
        Assert.Equal((null, 1), await DraftAsync());

        // Another file came first, and this version isn't of it.
        packed = await SaveAsync(1);
        await studio.AddAsync(CheckedFiles.Work(Boat, "3.0.0"), work, draft: packed);
        Assert.Equal((null, 1), await DraftAsync());
    }

    [PostgresFact]
    public async Task A_remix_takes_only_versions_made_from_its_draft()
    {
        await using var studio = await Studio.CreateAsync();
        var remix = await studio.AddTitleAsync("A remix");
        await using var db = studio.Open();
        db.RemixCopies.Add(new RemixCopy
        {
            WorkId = remix, WorkspaceId = Studio.Workspace, RequestId = Guid.NewGuid(), Recipient = "recipient", GrantId = Guid.NewGuid(),
            Grantor = "original", SourceWorkId = Guid.NewGuid(), ReleaseId = Guid.NewGuid(), Credit = "From a boat", TermsVersion = "1",
            Digest = new string('a', 64), Terms = "Free with credit", Components = ["text"], CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        var file = CheckedFiles.Work(Boat);

        Assert.Equal(PackageRejections.Remix, (await studio.AddAsync(file, remix)).ErrorCode);
        Assert.Equal(0, await db.WorkReleases.CountAsync());

        var made = await studio.AddAsync(file, remix, draft: Guid.NewGuid());
        Assert.Equal((WorkUploadStatus.Ready, (Guid?)remix), (made.Status, made.WorkId));
        // Its id is known now, and a file with it still comes from elsewhere.
        Assert.Equal(PackageRejections.Remix, (await studio.AddAsync(CheckedFiles.Work(Boat, "2.0.0"))).ErrorCode);
    }

    [PostgresFact]
    public async Task The_source_part_counts_for_the_storage_of_the_workspace()
    {
        await using var studio = await Studio.CreateAsync(storageMb: 1);
        var noise = new byte[400_000];
        Random.Shared.NextBytes(noise);
        var first = await studio.AddAsync(CheckedFiles.Work(Boat, source: noise, files: ("data.txt", new byte[200_000])));

        var release = await studio.ReleaseAsync(first);
        // The uploaded file has both, stored as they are.
        Assert.Equal(first.ArchiveBytes, release.SourceBytes);
        Assert.InRange(release.PackageBytes, 200_000, first.ArchiveBytes - 400_000);
        await using var db = studio.Open();
        Assert.Equal(first.ArchiveBytes + await db.ReleaseFiles.SumAsync(f => f.Bytes),
            await RetainedStorage.UsedBytesAsync(db, Studio.Workspace, default));

        // The files alone would fit.
        var refused = await studio.AddAsync(CheckedFiles.Work(Boat, "2.0.0", source: noise));
        Assert.Equal((WorkUploadStatus.Failed, PackageRejections.RetainedQuotaExceeded), (refused.Status, refused.ErrorCode));
        Assert.Equal(WorkUploadStatus.Ready, (await studio.AddAsync(CheckedFiles.Work(Boat, "2.0.0"))).Status);
    }

    [PostgresFact]
    public async Task The_cover_of_the_file_becomes_a_picture_once()
    {
        await using var studio = await Studio.CreateAsync();
        var (blue, red) = (TestImages.Png(1200, 675), TestImages.Png(1200, 675, new(0xFFCC0000)));
        var first = await studio.AddAsync(CheckedFiles.Work(Boat, cover: blue));

        var cover = Assert.Single(await studio.CoversAsync(first));
        Assert.Equal((WorkMediaStatus.Pending, AyrBuilder.Sha256(blue), (long)blue.Length, 1200, 675, ImageFormat.Png),
            (cover.Status, cover.SourceSha256, cover.SourceBytes, cover.SourceWidth, cover.SourceHeight, cover.SourceFormat));
        Assert.Equal((await studio.TitleAsync(first)).CoverSha256, cover.SourceSha256);
        Assert.Equal(blue, Assert.Single(studio.Pictures.Sources, source => source.Key == cover.Id).Value);

        await studio.AddAsync(CheckedFiles.Work(Boat, "1.1.0", cover: blue));
        Assert.Equal(cover.Id, Assert.Single(await studio.CoversAsync(first)).Id);
        Assert.Single(studio.Pictures.Sources);

        // The version before keeps its own.
        await studio.AddAsync(CheckedFiles.Work(Boat, "2.0.0", cover: red));
        Assert.Equal([AyrBuilder.Sha256(blue), AyrBuilder.Sha256(red)], (await studio.CoversAsync(first)).Select(c => c.SourceSha256));
        Assert.Equal(2, studio.Pictures.Sources.Count);

        // A refused file leaves none.
        Assert.Equal(PackageRejections.VersionExists,
            (await studio.AddAsync(CheckedFiles.Work(Boat, "2.0.0", cover: TestImages.Png(1200, 675, new(0xFF00CC00))))).ErrorCode);
        Assert.Equal(2, studio.Pictures.Sources.Count);
        Assert.Equal(2, (await studio.CoversAsync(first)).Count);
    }

    [PostgresFact]
    public async Task A_cover_that_cant_be_shown_doesnt_refuse_the_version()
    {
        await using var studio = await Studio.CreateAsync();
        // Three bytes with the name of a picture.
        var first = await studio.AddAsync(CheckedFiles.Work(Boat));

        Assert.Equal(WorkUploadStatus.Ready, first.Status);
        var cover = Assert.Single(await studio.CoversAsync(first));
        Assert.Equal((WorkMediaStatus.Failed, true), (cover.Status, cover is { ErrorCode: not null, ProcessedAt: not null }));

        // The same again tells it once.
        await studio.AddAsync(CheckedFiles.Work(Boat, "1.1.0"));
        Assert.NotEqual(cover.Id, Assert.Single(await studio.CoversAsync(first)).Id);
        Assert.Empty(studio.Pictures.Sources);

        // Where no pictures are made, a version has none.
        studio.Pictures.CanUpload = false;
        var kite = await studio.AddAsync(CheckedFiles.Work(Kite, cover: TestImages.Png(1200, 675)));
        Assert.Equal(WorkUploadStatus.Ready, kite.Status);
        Assert.Empty(await studio.CoversAsync(kite));
    }

    /// <summary>Copying the files takes a while, in which a plan can end or a file can be replaced.</summary>
    [PostgresFact]
    public async Task The_commit_asks_again_for_the_right_to_publish_and_for_the_uploaded_file()
    {
        await using var studio = await Studio.CreateAsync();
        var file = CheckedFiles.Work(Boat);

        await studio.AddAsync(file, commit: async (commit, work, rights) =>
        {
            await Assert.ThrowsAsync<PublishingEndedException>(() => commit(work, rights with { CanActivate = false }));
            await Assert.ThrowsAsync<InvalidDataException>(() => commit(work with { Sha256 = new string('b', 64) }, rights));
        });

        await using var db = studio.Open();
        Assert.Equal((0, 0), (await db.Works.CountAsync(), await db.WorkReleases.CountAsync()));
        studio.Entitlements.With(new PublishingEntitlement(Studio.Workspace, true, DateTimeOffset.UtcNow));
        Assert.Equal(PackageRejections.PublishingEnded, (await studio.AddAsync(file)).ErrorCode);
    }

    /// <summary>A workspace and what its worker does with each upload.</summary>
    private sealed class Studio(TemporaryDatabase database) : IAsyncDisposable
    {
        public const string Workspace = "studio", Other = "other-studio";
        private readonly FakeMemberships memberships = new FakeMemberships()
            .With(Workspace, "maker", WorkspaceRole.Member).With(Other, "maker", WorkspaceRole.Member);

        public FakeEntitlements Entitlements { get; } = new();
        public KeptPictures Pictures { get; } = new();

        public static async Task<Studio> CreateAsync(int? titles = null, int? storageMb = null)
        {
            var studio = new Studio(await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString));
            await using var db = studio.Open();
            await db.Database.MigrateAsync();
            foreach (var workspace in new[] { Workspace, Other })
                studio.Entitlements.With(new PublishingEntitlement(workspace, true, DateTimeOffset.UtcNow.AddDays(1),
                    Limits: new Dictionary<string, int?> { ["games"] = titles, ["retained_bytes_mb"] = storageMb }));
            return studio;
        }

        public AyrportDbContext Open() =>
            new(new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options);

        public async Task<Guid> AddTitleAsync(string name)
        {
            await using var db = Open();
            var title = TestVersions.Work(Workspace, name);
            db.Works.Add(title);
            await db.SaveChangesAsync();
            return title.Id;
        }

        /// <summary>Uploads the file and takes it in, or refuses it, as a worker does. Returns the finished upload.</summary>
        /// <param name="draft">The revision of the title's draft that Studio packed.</param>
        /// <param name="commit">What to do in place of the one commit.</param>
        public async Task<WorkUploadRecord> AddAsync(byte[] file, Guid? title = null, string workspace = Workspace, Guid? draft = null,
            Func<Func<CheckedWork, PublisherRights, Task>, CheckedWork, PublisherRights, Task>? commit = null)
        {
            await using var db = Open();
            var committer = new ReleaseCommitter(db, Entitlements, memberships, Pictures, TimeProvider.System, NullLogger.Instance);
            var id = Guid.NewGuid();
            new WorkUploadStore(db).Add(new NewUpload(
                id, title, workspace, "maker", file.Length, AyrBuilder.Sha256(file), $"uploads/{id:N}",
                DateTimeOffset.UtcNow, draft));
            await db.SaveChangesAsync();
            Assert.True(await UploadTransitions.StartAsync(db, id, WorkUploadStatus.Pending, null, DateTimeOffset.UtcNow, default));
            var upload = await db.WorkUploads.AsNoTracking().SingleAsync(u => u.Id == id);
            var folder = Directory.CreateTempSubdirectory("ayrport-commit-").FullName;
            try
            {
                var work = (await CheckedFiles.TakeAsync(folder, file)).Work;
                var rights = await committer.RightsAsync(upload, default);
                await committer.RequireRoomAsync(upload, work, rights, default);
                var cover = await committer.SendCoverAsync(upload, work, Path.Combine(folder, "files"), default);
                async Task CommitAsync(CheckedWork checkedWork, PublisherRights now)
                {
                    await using var transaction = await db.Database.BeginTransactionAsync();
                    await committer.CommitAsync(
                        upload, checkedWork, cover, new Dictionary<string, long>(), $"releases/{id:N}", now, default);
                    await transaction.CommitAsync();
                }
                await (commit is null ? CommitAsync(work, rights) : commit(CommitAsync, work, rights));
            }
            catch (Exception error)
            {
                if (!await committer.RefuseAsync(id, error, default)) throw;
            }
            finally
            {
                await committer.DropCoverAsync();
                Directory.Delete(folder, recursive: true);
            }
            return await db.WorkUploads.AsNoTracking().SingleAsync(u => u.Id == id);
        }

        public async Task<WorkRecord> TitleAsync(WorkUploadRecord upload)
        {
            await using var db = Open();
            return await db.Works.SingleAsync(g => g.Id == upload.WorkId);
        }

        public async Task<WorkReleaseRecord> ReleaseAsync(WorkUploadRecord upload)
        {
            await using var db = Open();
            return await db.WorkReleases.SingleAsync(r => r.Id == upload.ReleaseId);
        }

        public async Task<IReadOnlyList<WorkMediaRecord>> CoversAsync(WorkUploadRecord upload)
        {
            await using var db = Open();
            return await db.WorkMedia.Where(m => m.WorkId == upload.WorkId && m.Kind == WorkMediaKind.Cover && m.DeletedAt == null)
                .OrderBy(m => m.CreatedAt).ToListAsync();
        }

        public ValueTask DisposeAsync() => database.DisposeAsync();
    }
}
