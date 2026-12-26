using Ayrport.Application.Access;
using Ayrport.Application.Players;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using FluentValidation;
using MediatR;

namespace Ayrport.Tests.Application;

/// <summary>
/// Cloud saves and the player's own saves (D5): the slot, data, size and request-key checks in the routes' order, the
/// game's access, ETag preconditions, request-key replays, the slot limit and the operator's data deletion.
/// </summary>
public sealed class SaveHandlersTests
{
    private const string Workspace = "ws_studio";
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly GameSnapshot Playable =
        new(Guid.NewGuid(), Workspace, GameAudience.Public, true, true, false);
    private static readonly GameSnapshot Hidden =
        new(Guid.NewGuid(), Workspace, GameAudience.Private, false, true, false);

    private readonly FakeSaves saves = new();
    private readonly GameReadService access = new(new FakeGames().With(Playable).With(Hidden), new FakeGrants(),
        new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1))), new FakeMemberships(),
        new FakeMakers(), new FixedClock(Now));

    private PutGameSaveCommandHandler Put() => new(access, saves, new FixedClock(Now));

    private static PutGameSaveCommand Write(string slot = "slot1", string? data = "{\"level\":1}",
        string? key = null, string ifMatch = "", string ifNoneMatch = "*", Guid? gameId = null) =>
        new("player", gameId ?? Playable.Id, false, slot, data, key, ifMatch, ifNoneMatch);

    [Fact]
    public void Etags_name_revisions_exactly()
    {
        var revision = Guid.Parse("0123456789abcdef0123456789abcdef");
        Assert.Equal("\"0123456789abcdef0123456789abcdef\"", SaveRevisions.Etag(revision));
        Assert.Equal(revision, SaveRevisions.Parse("\"0123456789abcdef0123456789abcdef\""));
        foreach (var invalid in new[] { "", "*", "0123456789abcdef0123456789abcdef", "W/\"0123456789abcdef0123456789abcdef\"",
                     "\"01234567-89ab-cdef-0123-456789abcdef\"", "\"bogus\"" })
            Assert.Null(SaveRevisions.Parse(invalid));
    }

    [Fact]
    public void A_write_checks_the_slot_then_the_data_then_its_size_then_the_request_key()
    {
        var validator = new PutGameSaveCommandValidator();
        var slot = "Invalid save slot.";
        var noData = "Save data is required.";
        var tooLarge = "Save data exceeds 1 MiB.";
        var key = "Invalid save request key.";
        var huge = $"\"{new string('x', SaveSlots.MaxDataBytes)}\"";

        Assert.Null(Validators.MessageOf(validator, Write(key: $"  {new string('k', 128)}  ")));
        Assert.Null(Validators.MessageOf(validator, Write(slot: new string('A', 64), data: "null", key: "   ")));
        Assert.Null(Validators.MessageOf(validator, Write(data: $"\"{new string('x', SaveSlots.MaxDataBytes - 2)}\"")));
        Assert.Equal(slot, Validators.MessageOf(validator, Write(slot: "bad!slot", data: null, key: new string('k', 129))));
        Assert.Equal(slot, Validators.MessageOf(validator, Write(slot: new string('A', 65))));
        Assert.Equal(slot, Validators.MessageOf(validator, Write(slot: "main\n")));
        Assert.Equal(noData, Validators.MessageOf(validator, Write(data: null, key: new string('k', 129))));
        Assert.Equal(tooLarge, Validators.MessageOf(validator, Write(data: huge, key: new string('k', 129))));
        Assert.Equal(key, Validators.MessageOf(validator, Write(key: new string('k', 129))));
        Assert.Equal(key, Validators.MessageOf(validator, Write(key: "a\u0001b")));
    }

    [Fact]
    public async Task A_new_slot_needs_if_none_match_star_and_room_under_the_limit()
    {
        var created = await Put().Handle(Write(key: " k1 "), CancellationToken.None);

        var write = Assert.Single(saves.Writes);
        Assert.Equal(GameSaveOutcome.Ok, created.Outcome);
        Assert.Equal(new SaveSummaryView("slot1", SaveRevisions.Etag(write.Revision), Now), created.Value);
        Assert.Equal((null, 10, "k1", "*"), (write.ExpectedRevision, write.MaxSlots, write.RequestKey, write.Precondition));
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("{\"level\":1}"u8)),
            write.DataSha256);

        Assert.Equal(GameSaveOutcome.PreconditionRequired, (await Put().Handle(Write(ifNoneMatch: ""),
            CancellationToken.None)).Outcome);
        Assert.Equal(GameSaveOutcome.PreconditionRequired, (await Put().Handle(Write(ifNoneMatch: "\"abc\""),
            CancellationToken.None)).Outcome);
        saves.Answer = SaveWriteOutcome.SlotLimit;
        Assert.Equal(GameSaveOutcome.SlotLimit, (await Put().Handle(Write(), CancellationToken.None)).Outcome);
        saves.Answer = SaveWriteOutcome.PlayerLimit;
        Assert.Equal(GameSaveOutcome.PlayerLimit, (await Put().Handle(Write(), CancellationToken.None)).Outcome);
        saves.Answer = SaveWriteOutcome.RevisionChanged;
        Assert.Equal(GameSaveOutcome.RevisionChanged, (await Put().Handle(Write(), CancellationToken.None)).Outcome);
        saves.Answer = SaveWriteOutcome.WriteConflict;
        Assert.Equal(GameSaveOutcome.WriteConflict, (await Put().Handle(Write(), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task A_change_needs_the_current_revision_and_if_match_wins_over_if_none_match()
    {
        var current = Guid.NewGuid();
        var changed = await Put().Handle(Write(ifMatch: SaveRevisions.Etag(current), ifNoneMatch: "*"),
            CancellationToken.None);

        Assert.Equal(GameSaveOutcome.Ok, changed.Outcome);
        var write = Assert.Single(saves.Writes);
        Assert.Equal((current, SaveRevisions.Etag(current)), (write.ExpectedRevision, write.Precondition));

        Assert.Equal(GameSaveOutcome.RevisionChanged, (await Put().Handle(Write(ifMatch: "\"bogus\""),
            CancellationToken.None)).Outcome);
        Assert.Single(saves.Writes);
    }

    [Fact]
    public async Task A_retried_request_answers_its_first_result_and_a_reused_key_is_refused()
    {
        var revision = Guid.NewGuid();
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("{\"level\":1}"u8));
        saves.Mutation = new SaveMutation("slot1", hash, "*", revision, Now.AddMinutes(-1));

        var replay = await Put().Handle(Write(key: "k1"), CancellationToken.None);
        Assert.Equal(new SaveSummaryView("slot1", SaveRevisions.Etag(revision), Now.AddMinutes(-1)), replay.Value);
        Assert.Empty(saves.Writes);

        Assert.Equal(GameSaveOutcome.KeyReused, (await Put().Handle(Write(key: "k1", data: "{\"level\":2}"),
            CancellationToken.None)).Outcome);
        Assert.Equal(GameSaveOutcome.KeyReused, (await Put().Handle(Write(slot: "slot2", key: "k1"),
            CancellationToken.None)).Outcome);
        Assert.Equal(GameSaveOutcome.KeyReused, (await Put().Handle(Write(key: "k1", ifMatch: SaveRevisions.Etag(revision)),
            CancellationToken.None)).Outcome);
        // Without a key nothing is looked up.
        await Put().Handle(Write(), CancellationToken.None);
        Assert.Equal(["k1", "k1", "k1", "k1"], saves.KeyLookups);
    }

    [Fact]
    public async Task A_retry_cannot_swap_the_precondition_header_with_the_same_value()
    {
        var revision = Guid.NewGuid();
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("{\"level\":1}"u8));
        saves.Mutation = new SaveMutation("slot1", hash, "*", revision, Now);
        Assert.Equal(GameSaveOutcome.RevisionChanged, (await Put().Handle(
            Write(key: "k1", ifMatch: "*", ifNoneMatch: ""), CancellationToken.None)).Outcome);
        var tag = SaveRevisions.Etag(revision);
        saves.Mutation = saves.Mutation with { Precondition = tag };
        Assert.Equal(GameSaveOutcome.PreconditionRequired, (await Put().Handle(
            Write(key: "k1", ifNoneMatch: tag), CancellationToken.None)).Outcome);
        Assert.Empty(saves.Writes);
    }

    [Theory]
    [InlineData(SaveWriteOutcome.RevisionChanged)]
    [InlineData(SaveWriteOutcome.WriteConflict)]
    [InlineData(SaveWriteOutcome.SlotLimit)]
    [InlineData(SaveWriteOutcome.PlayerLimit)]
    public async Task A_retry_racing_the_original_write_returns_its_committed_revision(SaveWriteOutcome outcome)
    {
        var revision = Guid.NewGuid();
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("{\"level\":1}"u8));
        saves.MutationOnWrite = new SaveMutation("slot1", hash, "*", revision, Now);
        saves.Answer = outcome;

        var replay = await Put().Handle(Write(key: "k1"), CancellationToken.None);
        Assert.Equal(new SaveSummaryView("slot1", SaveRevisions.Etag(revision), Now), replay.Value);
        Assert.Equal(["k1", "k1"], saves.KeyLookups);
        Assert.Empty(saves.Writes);
    }

    [Fact]
    public async Task Saves_follow_the_games_access_and_need_a_signed_in_player()
    {
        Assert.Equal(GameSaveOutcome.NotFound, (await Put().Handle(Write(gameId: Hidden.Id), CancellationToken.None)).Outcome);
        Assert.Equal(GameSaveOutcome.SignInRequired, (await Put().Handle(Write() with { Subject = null },
            CancellationToken.None)).Outcome);
        var list = new ListGameSavesQueryHandler(access, saves);
        Assert.Equal(GameSaveOutcome.NotFound, (await list.Handle(new ListGameSavesQuery("player", Hidden.Id, false),
            CancellationToken.None)).Outcome);
        var get = new GetGameSaveQueryHandler(access, saves);
        Assert.Equal(GameSaveOutcome.SignInRequired, (await get.Handle(new GetGameSaveQuery(null, Playable.Id, false,
            "slot1"), CancellationToken.None)).Outcome);
        var delete = new DeleteGameSaveCommandHandler(access, saves);
        Assert.Equal(GameSaveOutcome.NotFound, await delete.Handle(new DeleteGameSaveCommand("player", Hidden.Id,
            false, "slot1", "\"0123456789abcdef0123456789abcdef\""), CancellationToken.None));
        Assert.Empty(saves.Writes);
        Assert.Empty(saves.Deletes);
    }

    [Fact]
    public async Task Saves_keep_working_once_the_workspace_has_spent_its_delivery_allowance()
    {
        // The cap gates delivery only (the catalog, the page, the launch and game files): a player mid-session
        // still saves (SP-B-01).
        var spent = new GameReadService(new FakeGames().With(Playable), new FakeGrants(),
            new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
                Limits: new Dictionary<string, int?> { ["monthly_delivery_mb"] = 1 })), new FakeMemberships(),
            new FakeMakers(), new FixedClock(Now), new SpentDelivery());
        Assert.Equal(AccessDecision.DownloadLimit, (await spent.ReadToPlayAsync(Playable.Id, "player")).Decision);

        var put = await new PutGameSaveCommandHandler(spent, saves, new FixedClock(Now)).Handle(Write(),
            CancellationToken.None);
        Assert.Equal(GameSaveOutcome.Ok, put.Outcome);
        Assert.Equal(GameSaveOutcome.Ok, (await new ListGameSavesQueryHandler(spent, saves).Handle(
            new ListGameSavesQuery("player", Playable.Id, false), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task A_slot_is_read_with_its_revision_and_deleted_at_exactly_that_revision()
    {
        var revision = Guid.NewGuid();
        saves.Slots["slot1"] = new StoredSave("slot1", revision, Now, "{\"level\":3}");
        var get = new GetGameSaveQueryHandler(access, saves);
        var read = await get.Handle(new GetGameSaveQuery("player", Playable.Id, false, "slot1"), CancellationToken.None);
        Assert.Equal((SaveRevisions.Etag(revision), 3), (read.Value!.Revision, read.Value.Data.GetProperty("level").GetInt32()));
        Assert.Equal(GameSaveOutcome.SaveNotFound, (await get.Handle(new GetGameSaveQuery("player", Playable.Id, false,
            "slot2"), CancellationToken.None)).Outcome);

        var list = await new ListGameSavesQueryHandler(access, saves).Handle(
            new ListGameSavesQuery("player", Playable.Id, false), CancellationToken.None);
        Assert.Equal([new SaveSummaryView("slot1", SaveRevisions.Etag(revision), Now)], list.Value);

        var delete = new DeleteGameSaveCommandHandler(access, saves);
        Assert.Equal(GameSaveOutcome.PreconditionRequired, await delete.Handle(new DeleteGameSaveCommand("player",
            Playable.Id, false, "slot1", ""), CancellationToken.None));
        Assert.Equal(GameSaveOutcome.RevisionChanged, await delete.Handle(new DeleteGameSaveCommand("player",
            Playable.Id, false, "slot1", SaveRevisions.Etag(Guid.NewGuid())), CancellationToken.None));
        Assert.Equal(GameSaveOutcome.Ok, await delete.Handle(new DeleteGameSaveCommand("player", Playable.Id, false,
            "slot1", SaveRevisions.Etag(revision)), CancellationToken.None));
    }

    [Fact]
    public void Reads_and_deletes_of_a_slot_check_the_slot_first()
    {
        var problem = "Invalid save slot.";
        Assert.Equal(problem, Validators.MessageOf(new GetGameSaveQueryValidator(),
            new GetGameSaveQuery(null, Hidden.Id, false, "bad!slot")));
        Assert.Equal(problem, Validators.MessageOf(new DeleteGameSaveCommandValidator(),
            new DeleteGameSaveCommand(null, Hidden.Id, false, "bad!slot", "")));
        Assert.Null(Validators.MessageOf(new GetGameSaveQueryValidator(),
            new GetGameSaveQuery(null, Hidden.Id, false, "Slot_1-a")));
    }

    [Fact]
    public async Task The_players_own_saves_need_no_access_to_their_games()
    {
        var revision = Guid.NewGuid();
        saves.Slots["slot1"] = new StoredSave("slot1", revision, Now, "{}");
        saves.Mine.Add(new MySaveRow(Hidden.Id, "Hidden", "slot1", revision, Now));

        Assert.Equal([new MySaveSummaryView(Hidden.Id, "Hidden", "slot1", SaveRevisions.Etag(revision), Now)],
            await new ListMySavesQueryHandler(saves).Handle(new ListMySavesQuery("player"), CancellationToken.None));
        Assert.Equal(500, saves.Take);
        Assert.Null(await new ListMySavesQueryHandler(saves).Handle(new ListMySavesQuery(null), CancellationToken.None));

        var get = new GetMySaveQueryHandler(saves);
        Assert.Equal(GameSaveOutcome.Ok, (await get.Handle(new GetMySaveQuery("player", Hidden.Id, "slot1"),
            CancellationToken.None)).Outcome);
        Assert.Equal(GameSaveOutcome.SaveNotFound, (await get.Handle(new GetMySaveQuery("player", Hidden.Id, "other"),
            CancellationToken.None)).Outcome);
        Assert.Equal(GameSaveOutcome.SignInRequired, (await get.Handle(new GetMySaveQuery(null, Hidden.Id, "slot1"),
            CancellationToken.None)).Outcome);

        var delete = new DeleteMySaveCommandHandler(saves);
        Assert.Equal(GameSaveOutcome.PreconditionRequired, await delete.Handle(new DeleteMySaveCommand("player",
            Hidden.Id, "slot1", "*"), CancellationToken.None));
        Assert.Equal(GameSaveOutcome.Ok, await delete.Handle(new DeleteMySaveCommand("player", Hidden.Id, "slot1",
            SaveRevisions.Etag(revision)), CancellationToken.None));
        Assert.Equal(GameSaveOutcome.SignInRequired, await delete.Handle(new DeleteMySaveCommand(null, Hidden.Id,
            "slot1", SaveRevisions.Etag(revision)), CancellationToken.None));
    }

    private sealed class FakeSaves : IGameSaveStore
    {
        public Dictionary<string, StoredSave> Slots { get; } = new();
        public SaveMutation? Mutation { get; set; }
        public SaveMutation? MutationOnWrite { get; set; }
        public SaveWriteOutcome Answer { get; set; } = SaveWriteOutcome.Written;
        public List<SaveWrite> Writes { get; } = [];
        public List<(string, Guid)> Deletes { get; } = [];
        public List<string> KeyLookups { get; } = [];
        public List<MySaveRow> Mine { get; } = [];
        public int Take { get; private set; }

        public Task<IReadOnlyList<StoredSave>> ListAsync(Guid gameId, string subject, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StoredSave>>(Slots.Values.OrderBy(s => s.Slot, StringComparer.Ordinal).ToList());

        public Task<StoredSave?> GetAsync(Guid gameId, string subject, string slot, CancellationToken ct = default) =>
            Task.FromResult(Slots.GetValueOrDefault(slot));

        public Task<bool> DeleteAsync(Guid gameId, string subject, string slot, Guid revision,
            CancellationToken ct = default)
        {
            Deletes.Add((slot, revision));
            return Task.FromResult(Slots.TryGetValue(slot, out var save) && save.Revision == revision &&
                Slots.Remove(slot));
        }

        public Task<SaveMutation?> FindMutationAsync(Guid gameId, string subject, string requestKey,
            CancellationToken ct = default)
        {
            KeyLookups.Add(requestKey);
            return Task.FromResult(Mutation);
        }

        public Task<SaveWriteOutcome> WriteAsync(SaveWrite write, CancellationToken ct = default)
        {
            Mutation ??= MutationOnWrite;
            if (Answer == SaveWriteOutcome.Written)
                Writes.Add(write);
            return Task.FromResult(Answer);
        }

        public Task<IReadOnlyList<MySaveRow>> ListMineAsync(string subject, int take, CancellationToken ct = default)
        {
            Take = take;
            return Task.FromResult<IReadOnlyList<MySaveRow>>(Mine);
        }
    }

    private sealed class SpentDelivery : IWorkspaceDeliveryUsage
    {
        public Task<IReadOnlyDictionary<string, long>> GetManyAsync(IReadOnlyCollection<string> workspaceIds,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, long>>(workspaceIds.ToDictionary(id => id,
                _ => 1024L * 1024));
    }
}
