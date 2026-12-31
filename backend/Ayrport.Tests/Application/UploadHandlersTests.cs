using System.Reflection;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Format;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Application;

/// <summary>
/// Uploads: access before anything about the body, the decision, the declared and actual size against the workspace's
/// limit, the type, and nothing left in storage when the upload can't be recorded.
/// </summary>
public sealed class UploadHandlersTests
{
    private const string Workspace = "ws_studio";
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeStudioWorks store = new();
    private readonly FakeStorage storage = new();
    private readonly FakeUploads uploads = new();
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly FakeMemberships memberships = new FakeMemberships()
        .With(Workspace, "editor", WorkspaceRole.Member).With(Workspace, "viewer", WorkspaceRole.Viewer);
    private readonly FakeEntitlements entitlements = new FakeEntitlements()
        .With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
            Limits: new Dictionary<string, int?> { ["upload_bytes_mb"] = 2 }));

    private UploadAccess Access() => new(storage, store, Drafts(), memberships, entitlements, new FixedClock(Now));

    private readonly Guid draft = Guid.NewGuid();
    private long versions = 1;

    private IDraftStore Drafts()
    {
        var drafts = DispatchProxy.Create<IDraftStore, OneDraft>();
        ((OneDraft)(object)drafts).State = () => new DraftState(draft, 2, versions, 1);
        return drafts;
    }

    /// <summary>Each title has this draft.</summary>
    public class OneDraft : DispatchProxy
    {
        public Func<DraftState> State { get; set; } = null!;

        protected override object Invoke(MethodInfo? method, object?[]? args) => method!.Name == nameof(IDraftStore.StateAsync)
            ? Task.FromResult(State()) : throw new NotSupportedException(method.Name);
    }

    private UploadPackageCommandHandler Handler() => new(storage, uploads, Access(), unitOfWork, new FixedClock(Now));

    private async Task<StudioOutcome> OutcomeAsync(UploadPackageCommand upload) =>
        (await Handler().Handle(upload, CancellationToken.None)).Outcome;

    private static UploadPackageCommand Upload(Guid? workId = null, string? subject = "editor", long? length = 100,
        string? type = AyrFile.MediaType) => new(subject, Workspace, workId, length, type, Stream.Null);

    [Theory, InlineData(false), InlineData(true)]
    public async Task A_file_is_stored_and_recorded_as_pending(bool forTitle)
    {
        Guid? workId = forTitle ? store.Add(new EditableWork(Workspace)).Id : null;

        var result = await Handler().Handle(Upload(workId, type: "Application/vnd.ayrport.AYR+zip; x=1"), CancellationToken.None);

        Assert.Equal(StudioOutcome.Ok, result.Outcome);
        var (id, max) = Assert.Single(storage.Stored);
        Assert.Equal(2L * 1024 * 1024, max);
        Assert.Equal(new UploadView(id, "Pending", 42, workId), result.Value);
        Assert.Equal([new NewUpload(id, workId, Workspace, "editor", 42, "sha", "uploads/x.ayr", Now)], uploads.Added);
        Assert.Equal(1, unitOfWork.Saved);
    }

    [Fact]
    public async Task Nothing_about_the_body_is_checked_before_access_and_hiding()
    {
        var work = store.Add(new EditableWork(Workspace)).Id;
        var hidden = store.Add(new EditableWork(Workspace) { IsHidden = true }).Id;
        var tooLarge = 3L * 1024 * 1024;

        Assert.Equal(StudioOutcome.NotFound, await OutcomeAsync(Upload(work, "stranger", tooLarge, "text/plain")));
        Assert.Equal(StudioOutcome.NotFound, await OutcomeAsync(Upload(null, "stranger", tooLarge, "text/plain")));
        Assert.Equal(StudioOutcome.NotFound, await OutcomeAsync(Upload(Guid.NewGuid(), length: tooLarge)));
        Assert.Equal(StudioOutcome.NotFound, await OutcomeAsync(Upload(work) with { WorkspaceId = "ws_other" }));
        Assert.Equal(StudioOutcome.Forbidden, await OutcomeAsync(Upload(work, "viewer", tooLarge, "text/plain")));
        Assert.Equal(StudioOutcome.Hidden, await OutcomeAsync(Upload(hidden, length: tooLarge, type: "text/plain")));
        Assert.Equal(StudioOutcome.PackageTooLarge, await OutcomeAsync(Upload(work, length: tooLarge, type: "text/plain")));
        foreach (var type in new[] { "text/plain", "application/zip", null })
            Assert.Equal(StudioOutcome.PackageTypeRequired, await OutcomeAsync(Upload(work, type: type)));
        entitlements.With(new PublishingEntitlement(Workspace, true, Now));
        Assert.Equal(StudioOutcome.PublisherOffline, await OutcomeAsync(Upload(work)));
        Assert.Equal(StudioOutcome.PublisherOffline, await OutcomeAsync(Upload()));
        Assert.Empty(storage.Stored);
    }

    [Fact]
    public async Task A_version_from_Studio_is_of_the_draft_that_is_there()
    {
        var work = store.Add(new EditableWork(Workspace)).Id;

        Assert.Equal(StudioOutcome.DraftConflict, await OutcomeAsync(Upload(work) with { Draft = Guid.NewGuid() }));
        // Who may not write it learns nothing about it.
        Assert.Equal(StudioOutcome.NotFound, await OutcomeAsync(Upload(work, "stranger") with { Draft = Guid.NewGuid() }));
        Assert.Equal(StudioOutcome.Forbidden, await OutcomeAsync(Upload(work, "viewer") with { Draft = Guid.NewGuid() }));
        // The draft knows nothing of a version that came since it was saved.
        versions = 2;
        Assert.Equal(StudioOutcome.DraftConflict, await OutcomeAsync(Upload(work) with { Draft = draft }));
        Assert.Empty(storage.Stored);
        versions = 1;
        Assert.Equal(StudioOutcome.Ok, await OutcomeAsync(Upload(work) with { Draft = draft }));
        Assert.Equal(draft, Assert.Single(uploads.Added).DraftRevision);
        Assert.False(new UploadPackageCommandValidator().Validate(Upload() with { Draft = draft }).IsValid);
    }

    [Fact]
    public async Task A_remix_takes_only_what_was_made_from_its_draft()
    {
        var work = store.Add(new EditableWork(Workspace) { RemixCredit = "From a boat" }).Id;

        Assert.Equal(StudioOutcome.NotFound, await OutcomeAsync(Upload(work)));
        Assert.Equal(StudioOutcome.DraftConflict, await OutcomeAsync(Upload(work) with { Draft = Guid.NewGuid() }));
        Assert.Empty(storage.Stored);
        Assert.Equal(StudioOutcome.Ok, await OutcomeAsync(Upload(work) with { Draft = draft }));
    }

    [Fact]
    public async Task Without_storage_and_processing_nothing_is_read()
    {
        storage.CanUpload = false;
        Assert.Equal(StudioOutcome.UploadsUnavailable, await OutcomeAsync(Upload(Guid.NewGuid())));
        Assert.Empty(store.Finds);
        Assert.Equal(0, memberships.Reads);
    }

    [Fact]
    public async Task The_limit_defaults_to_256_MiB_and_never_exceeds_it()
    {
        entitlements.With(new PublishingEntitlement(Workspace, true, Now.AddDays(1)));
        await OutcomeAsync(Upload(length: null));
        entitlements.With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
            Limits: new Dictionary<string, int?> { ["upload_bytes_mb"] = 4096 }));
        await OutcomeAsync(Upload(length: 0));

        Assert.Equal([256L * 1024 * 1024, 256L * 1024 * 1024], storage.Stored.Select(s => s.Max));
    }

    [Theory]
    [InlineData(PackageStoreOutcome.TooLarge, StudioOutcome.PackageTooLarge)]
    [InlineData(PackageStoreOutcome.Empty, StudioOutcome.EmptyPackage)]
    public async Task A_body_larger_than_declared_or_empty_is_refused_and_not_recorded(PackageStoreOutcome stored,
        StudioOutcome outcome)
    {
        storage.Answer = new StoredPackage(stored);

        Assert.Equal(outcome, await OutcomeAsync(Upload()));
        Assert.Empty(uploads.Added);
        Assert.Equal(0, unitOfWork.Saved);
    }

    [Fact]
    public async Task What_was_stored_is_removed_when_the_upload_cant_be_recorded()
    {
        unitOfWork.Failure = new InvalidOperationException("database down");

        await Assert.ThrowsAsync<InvalidOperationException>(() => OutcomeAsync(Upload()));

        Assert.Equal([storage.Stored[0].Id], storage.Discarded);
    }

    [Fact]
    public async Task Parts_need_the_right_to_publish_and_expire()
    {
        var part = new StoreUploadPartCommand("editor", Workspace, null, "application/octet-stream", Stream.Null);
        async Task<StudioOutcome> StageAsync(StoreUploadPartCommand command) =>
            (await Handler().Handle(command, CancellationToken.None)).Outcome;

        Assert.Equal(StudioOutcome.NotFound, await StageAsync(part with { Subject = "stranger" }));
        Assert.Equal(StudioOutcome.Forbidden, await StageAsync(part with { Subject = "viewer" }));
        Assert.Equal(StudioOutcome.PackageTooLarge, await StageAsync(part with { ContentLength = 3 * 1024 * 1024 }));
        Assert.Equal(StudioOutcome.PartTypeRequired, await StageAsync(part with { ContentType = AyrFile.MediaType }));
        Assert.Empty(storage.Stored);

        uploads.Missing = true;
        var expired = new UploadParts([Guid.CreateVersion7(Now.AddHours(-2))], new string('0', 64));
        Assert.Equal(StudioOutcome.InvalidUploadParts, await OutcomeAsync(Upload() with { Parts = expired }));
        var hidden = store.Add(new EditableWork(Workspace) { IsHidden = true }).Id;
        Assert.Equal(StudioOutcome.Hidden, await OutcomeAsync(Upload(hidden) with { Parts = expired }));
        Assert.Empty(storage.Stored);
        Assert.Empty(uploads.Added);
    }

    [Fact]
    public async Task An_upload_is_shown_to_the_workspace_editors()
    {
        var handler = new GetUploadQueryHandler(uploads, memberships);
        var uploadId = Guid.NewGuid();

        Assert.Equal(new UploadView(uploadId, "Ready", 1), await handler.Handle(
            new GetUploadQuery("editor", Workspace, uploadId), CancellationToken.None));
        Assert.Null(await handler.Handle(new GetUploadQuery("viewer", Workspace, uploadId), CancellationToken.None));
        Assert.Null(await handler.Handle(new GetUploadQuery("editor", "ws_other", uploadId), CancellationToken.None));
        Assert.Equal([(uploadId, Workspace)], uploads.Reads);
    }

    private sealed class FakeStorage : IPackageUploadStorage
    {
        public bool CanUpload { get; set; } = true;
        public StoredPackage Answer { get; set; } = new(PackageStoreOutcome.Stored, 42, "sha", "uploads/x.ayr");
        public List<(Guid Id, long Max)> Stored { get; } = [];
        public List<Guid> Discarded { get; } = [];

        public Task<StoredPackage> StoreAsync(Guid uploadId, Stream body, long maxBytes, CancellationToken ct = default)
        {
            Stored.Add((uploadId, maxBytes));
            return Task.FromResult(Answer);
        }

        public Task<StoredPackage> StorePartAsync(Guid key, Stream body, long maxBytes, CancellationToken ct) =>
            StoreAsync(key, body, maxBytes, ct);

        public Task<StoredPackage> AssembleAsync(Guid uploadId, Guid[] keys, string sha256, long maxBytes, CancellationToken ct) =>
            StoreAsync(uploadId, Stream.Null, maxBytes, ct);

        public Task DiscardPartsAsync(Guid[] keys) => Task.CompletedTask;

        public Task DiscardAsync(Guid uploadId, CancellationToken ct = default)
        {
            Discarded.Add(uploadId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUploads : IWorkUploadStore
    {
        public bool Missing { get; set; }
        public List<NewUpload> Added { get; } = [];
        public List<(Guid, string)> Reads { get; } = [];

        public void Add(NewUpload upload) => Added.Add(upload);

        public Task<UploadView?> GetAsync(Guid uploadId, string workspaceId, CancellationToken ct = default)
        {
            Reads.Add((uploadId, workspaceId));
            return Task.FromResult(Missing ? null : new UploadView(uploadId, "Ready", 1));
        }
    }
}
