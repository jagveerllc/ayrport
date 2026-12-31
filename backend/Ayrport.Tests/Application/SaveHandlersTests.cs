using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Players;
using Ayrport.Application.WorkServices;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Application;

/// <summary>
/// Saves and the player's own saves: what the store says becomes the format's answers, and a save needs neither the delivery
/// allowance of a workspace nor, for its player, access to its title.
/// </summary>
public sealed class SaveHandlersTests
{
    private const string Workspace = "ws_studio";
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly WorkSnapshot Playable = new(Guid.NewGuid(), Workspace, WorkAudience.Public, true, true, false);
    private static readonly WorkServiceCaller Player = new(Playable.Id, "player", false);

    private readonly FakeSaves saves = new();

    private WorkSavesHandler Handler => new(saves, new FixedClock(Now));

    [Fact]
    public async Task A_save_is_written_with_the_revision_it_replaces_and_the_version_that_wrote_it()
    {
        var saved = await Handler.Handle(new SaveCommand(Player, "slot1", JsonElement.Parse("""{"level":1}"""), 4, "1.2.0"),
            CancellationToken.None);

        var write = Assert.Single(saves.Writes);
        Assert.Equal((Playable.Id, "player", "slot1", 4L, "1.2.0", Now),
            (write.WorkId, write.Subject, write.Slot, write.Before, write.SavedBy, write.Now));
        Assert.Equal(new SavedSlot("slot1", 5, Now, "1.2.0"), saved);
    }

    [Theory]
    [InlineData(SaveOutcome.Changed, ServiceErrors.Conflict)]
    [InlineData(SaveOutcome.SlotsFull, ServiceErrors.Full)]
    [InlineData(SaveOutcome.PlayerFull, ServiceErrors.Full)]
    public async Task A_save_that_wasnt_stored_says_why(SaveOutcome outcome, string code)
    {
        saves.Answer = outcome;
        var error = await Assert.ThrowsAsync<WorkServiceException>(() => Handler.Handle(
            new SaveCommand(Player, "slot1", JsonElement.Parse("1"), null, "1.2.0"), CancellationToken.None));
        Assert.Equal(code, error.Code);
    }

    [Fact]
    public async Task A_slot_is_read_with_its_revision_and_deleted_at_exactly_that_revision()
    {
        saves.Slots["slot1"] = new(new("slot1", 7, Now, "1.2.0"), """{"level":3}""", 6);

        var loaded = await Handler.Handle(new LoadSaveQuery(Player, "slot1"), CancellationToken.None);
        Assert.Equal((7, 3, "1.2.0"), (loaded!.Revision, loaded.Data.GetProperty("level").GetInt32(), loaded.SavedBy));
        Assert.Null(await Handler.Handle(new LoadSaveQuery(Player, "slot2"), CancellationToken.None));
        Assert.Equal([new SavedSlot("slot1", 7, Now, "1.2.0")],
            (await Handler.Handle(new ListSavesQuery(Player), CancellationToken.None)).Saves);

        foreach (var other in new long?[] { 6, null })
            Assert.Equal(ServiceErrors.Conflict, (await Assert.ThrowsAsync<WorkServiceException>(() =>
                Handler.Handle(new DeleteSaveCommand(Player, "slot1", other), CancellationToken.None))).Code);
        Assert.Null(await Handler.Handle(new DeleteSaveCommand(Player, "slot1", 7), CancellationToken.None));
        Assert.Empty(saves.Slots);
    }

    [Fact]
    public async Task Saves_keep_working_once_the_workspace_has_spent_its_delivery_allowance()
    {
        var spent = new WorkReadService(new FakeWorks().With(Playable), new FakeGrants(), new FakeEntitlements().With(
                new PublishingEntitlement(Workspace, true, Now.AddDays(1),
                    Limits: new Dictionary<string, int?> { ["monthly_delivery_mb"] = 1 })),
            new FakeMemberships(), new FakeMakers(), new FixedClock(Now), new SpentDelivery());
        Assert.Equal(AccessDecision.DownloadLimit, (await spent.ReadToPlayAsync(Playable.Id, "player")).Decision);

        await new WorkServiceAccess(spent).RequireAsync(Player);
    }

    [Fact]
    public async Task The_players_own_saves_ask_nothing_about_their_titles()
    {
        saves.Slots["slot1"] = new(new("slot1", 7, Now, "1.2.0"), "{}", null);
        var mine = new MySavesHandler(saves, saves);

        Assert.Equal(500, Assert.Single(await mine.Handle(new ListMySavesQuery("player"), CancellationToken.None)).Revision);
        Assert.Equal(7, (await mine.Handle(new GetMySaveQuery("player", Playable.Id, "slot1"), CancellationToken.None))!.Revision);
        Assert.Null(await mine.Handle(new GetMySaveQuery("player", Playable.Id, "other"), CancellationToken.None));
        foreach (var (slot, revision, outcome) in new[]
                 {
                     ("other", 7L, MySaveDeletion.Gone), ("slot1", 6L, MySaveDeletion.Changed), ("slot1", 7L, MySaveDeletion.Deleted),
                     ("slot1", 7L, MySaveDeletion.Gone)
                 })
            Assert.Equal(outcome, await mine.Handle(new DeleteMySaveCommand("player", Playable.Id, slot, revision),
                CancellationToken.None));
    }

    private sealed class FakeSaves : IWorkSaveStore, IPlayerSaveStore
    {
        public Dictionary<string, StoredSave> Slots { get; } = [];
        public SaveOutcome Answer { get; set; } = SaveOutcome.Saved;
        public List<SaveWrite> Writes { get; } = [];

        public Task<IReadOnlyList<SavedSlot>> ListAsync(Guid workId, string subject, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SavedSlot>>([.. Slots.Values.Select(save => save.Slot)]);

        public Task<StoredSave?> FindAsync(Guid workId, string subject, string slot, CancellationToken ct = default) =>
            Task.FromResult(Slots.GetValueOrDefault(slot));

        public Task<(SaveOutcome Outcome, SavedSlot? Saved)> SaveAsync(SaveWrite write, CancellationToken ct = default)
        {
            Writes.Add(write);
            return Task.FromResult((Answer, Answer == SaveOutcome.Saved
                ? new SavedSlot(write.Slot, (write.Before ?? 0) + 1, write.Now, write.SavedBy) : null));
        }

        public Task<bool> DeleteAsync(Guid workId, string subject, string slot, long? revision, CancellationToken ct = default) =>
            Task.FromResult(!Slots.TryGetValue(slot, out var save) || save.Slot.Revision == revision && Slots.Remove(slot));

        /// <summary>One save, whose revision is how many were asked for.</summary>
        public Task<IReadOnlyList<MySaveView>> ListAsync(string subject, int take, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MySaveView>>([new(Playable.Id, "A game", "en", "slot1", take, Now)]);

        public IAsyncEnumerable<SaveExportItem> ExportAsync(string subject, Guid? workId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> DeleteAsync(string subject, Guid? workId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class SpentDelivery : IWorkspaceDeliveryUsage
    {
        public Task<IReadOnlyDictionary<string, long>> GetManyAsync(IReadOnlyCollection<string> workspaceIds,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, long>>(workspaceIds.ToDictionary(id => id, _ => 1024L * 1024));
    }
}
