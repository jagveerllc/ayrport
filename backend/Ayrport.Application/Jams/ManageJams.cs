using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using FluentValidation;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using MediatR;

namespace Ayrport.Application.Jams;

public sealed record ManagedJam(Jam Jam, string Revision);
public sealed record ManagedEntry(Guid JamId, Guid GameId, string Title, DateTimeOffset EnteredAt, string Revision)
{
    public string Id => $"{JamId:N}_{GameId:N}";

    public static bool Parse(string? value, out Guid jam, out Guid game)
    {
        jam = game = default;
        return value is { Length: 65 } && value[32] == '_' && Guid.TryParseExact(value[..32], "N", out jam)
            && Guid.TryParseExact(value[33..], "N", out game);
    }
}

public interface IJamAdministration
{
    Task<IReadOnlyList<ManagedJam>> ListAsync(Guid? after, string query, int take, CancellationToken ct);
    Task<IReadOnlyList<ManagedEntry>> EntriesAsync(string? after, string query, int take, CancellationToken ct);
    Task<ManagedJam?> LockAsync(Guid id, CancellationToken ct);
    Task<ManagedEntry?> LockEntryAsync(Guid id, Guid game, CancellationToken ct);
}

public sealed record JamItem(string Id, string Revision, Dictionary<string, string> Values, string[] Actions);
public sealed record ListManagedJams(string Subject, bool Entries, string? Query, string? Cursor)
    : IRequest<ListPage<JamItem>?>;

public sealed class ListManagedJamsValidator : AbstractValidator<ListManagedJams>
{
    public ListManagedJamsValidator()
    {
        RuleFor(x => x.Query).Must(q => q == null || PlainText.Fits(q, 100));
        RuleFor(x => x.Cursor).Must((r, c) => c == null || (r.Entries ? ManagedEntry.Parse(c, out _, out _)
            : c.Length == 32 && Guid.TryParseExact(c, "N", out _)));
    }
}

public sealed class ListManagedJamsHandler(AdministrationOptions options, AdministrationAccess access,
    IJamAdministration store, InstanceConfiguration instance, TimeProvider clock)
    : IRequestHandler<ListManagedJams, ListPage<JamItem>?>
{
    private const int PageSize = 25;
    public const string NewRevision = "new-1";

    internal static bool Editable(InstanceConfiguration instance) =>
        instance.Enabled("publishing") && instance.Enabled("delivery") && instance.Enabled("discovery");

    public async Task<ListPage<JamItem>?> Handle(ListManagedJams request, CancellationToken ct)
    {
        var capability = request.Entries ? "jam-entries.read" : "jams.read";
        if (!options.JamsEnabled || !await access.AdmitsAsync(request.Subject, capability, ct)) return null;
        var search = request.Query?.Trim() ?? "";
        if (request.Entries)
        {
            // Identify a submitted game without revealing a withdrawn or restricted title, or any votes.
            var entries = await store.EntriesAsync(request.Cursor, search, PageSize + 1, ct);
            return new(entries.Take(PageSize).Select(e => new JamItem(e.Id, e.Revision, new()
            {
                ["jam"] = e.Title, ["game"] = e.GameId.ToString("D"), ["enteredAt"] = Utc(e.EnteredAt)
            }, ["remove"])).ToList(), entries.Count > PageSize ? entries[PageSize - 1].Id : null);
        }

        var editable = Editable(instance);
        var result = new List<JamItem>();
        if (editable && request.Cursor == null && search == "")
            result.Add(new("new", NewRevision, new()
            {
                ["title"] = "", ["theme"] = "", ["description"] = "", ["startsAt"] = "", ["endsAt"] = "",
                ["votingEndsAt"] = "", ["phase"] = "New jam"
            }, ["create"]));
        var take = PageSize - result.Count;
        var rows = await store.ListAsync(request.Cursor is { } after ? Guid.ParseExact(after, "N") : null, search, take + 1, ct);
        var now = clock.GetUtcNow();
        foreach (var (jam, revision) in rows.Take(take))
            result.Add(new(jam.Id.ToString("D"), revision, new()
            {
                ["title"] = jam.Title, ["theme"] = jam.Theme, ["description"] = jam.Description,
                ["startsAt"] = Utc(jam.StartsAt), ["endsAt"] = Utc(jam.EndsAt),
                ["votingEndsAt"] = Utc(jam.VotingEndsAt), ["phase"] = jam.PhaseAt(now)
            }, editable ? ["edit", "delete"] : ["delete"]));
        return new(result, rows.Count > take ? rows[take - 1].Jam.Id.ToString("N") : null);
    }

    private static string Utc(DateTimeOffset instant) => instant.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
}

public sealed record ManageJam(string Subject, string Action, string ItemId, string Revision, string Reason,
    Guid RequestId, Dictionary<string, string>? Values) : IRequest<SelectionResult>
{
    private static DateTimeOffset? Instant(string value) => DateTimeOffset.TryParseExact(value,
        ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"], CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null;

    public SaveJamCommand? Draft()
    {
        if (Values is not { Count: 6 } fields || !fields.TryGetValue("title", out var title) ||
            !fields.TryGetValue("theme", out var theme) || !fields.TryGetValue("description", out var description) ||
            !fields.TryGetValue("startsAt", out var start) || !fields.TryGetValue("endsAt", out var end) ||
            !fields.TryGetValue("votingEndsAt", out var voting) || !PlainText.Fits(title, 80, true) ||
            !PlainText.Fits(theme, 160, true) || !PlainText.Fits(description, 2000)) return null;
        return new(Subject, null, title, theme, description, Instant(start), Instant(end), Instant(voting));
    }
}

public sealed class ManageJamValidator : AbstractValidator<ManageJam>
{
    public ManageJamValidator(IValidator<SaveJamCommand> validateJam)
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Revision).NotEmpty().Matches("^[a-zA-Z0-9_-]{1,128}\\z");
        RuleFor(x => x.Reason).Must(x => PlainText.Fits(x, 500, true));
        RuleFor(x => x.ItemId).Must((r, id) => r.Action switch
        {
            "create" => id == "new",
            "edit" or "delete" => Guid.TryParseExact(id, "D", out _),
            "remove" => ManagedEntry.Parse(id, out _, out _),
            _ => false
        });
        RuleFor(x => x.Values).Must((r, values) => r.Action is "create" or "edit"
            ? r.Draft() is { } draft && validateJam.Validate(draft).IsValid
            : values is null or { Count: 0 })
            .WithMessage("Check the jam details. Its start, end and voting deadline must be in order and in UTC.");
    }
}

public sealed class ManageJamHandler(AdministrationOptions options, AdministrationAccess access, IJamStore jams,
    IJamAdministration store, IAdministrationReceipts receipts, IUnitOfWork work, InstanceConfiguration instance)
    : IRequestHandler<ManageJam, SelectionResult>
{
    public async Task<SelectionResult> Handle(ManageJam request, CancellationToken ct)
    {
        var capability = request.Action == "remove" ? "jam-entries.remove" : "jams." + request.Action;
        if (!options.JamsEnabled || !await access.AdmitsAsync(request.Subject, capability, ct)) return new(SelectionOutcome.NotFound);
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.Subject, request.Action, request.ItemId, request.Revision, request.Reason, request.RequestId,
            Values = request.Values?.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray()
        })));
        await using var transaction = await work.BeginAsync(IsolationLevel.ReadCommitted, ct);
        if (await receipts.LockRequestAsync(request.RequestId, ct) is { } receipt)
            return receipt.Fingerprint == fingerprint
                ? new(SelectionOutcome.Applied, receipt.Revision) : new(SelectionOutcome.RequestConflict);
        var revision = "removed-" + request.RequestId.ToString("N");
        if (request.Action == "remove")
        {
            if (!ManagedEntry.Parse(request.ItemId, out var jamId, out var gameId) ||
                await store.LockEntryAsync(jamId, gameId, ct) is not { } entry) return new(SelectionOutcome.NotFound);
            if (entry.Revision != request.Revision) return new(SelectionOutcome.Stale);
            await jams.LeaveAsync(jamId, gameId, ct);
        }
        else
        {
            var create = request.Action == "create";
            var id = create ? Guid.CreateVersion7() : Guid.ParseExact(request.ItemId, "D");
            var expected = create ? ListManagedJamsHandler.NewRevision : (await store.LockAsync(id, ct))?.Revision;
            if (expected == null) return new(SelectionOutcome.NotFound);
            if (expected != request.Revision) return new(SelectionOutcome.Stale);
            if (request.Action == "delete") await jams.DeleteAsync(id, ct);
            else
            {
                if (!ListManagedJamsHandler.Editable(instance)) return new(SelectionOutcome.NotFound);
                await jams.SaveAsync(request.Draft()!.ToJam(id), ct);
                revision = (await store.LockAsync(id, ct))!.Revision;
            }
        }
        receipts.Record(request.RequestId, fingerprint, revision);
        await work.SaveAsync(SaveConflict.None, ct);
        await transaction.CommitAsync(SaveConflict.None, ct);
        return new(SelectionOutcome.Applied, revision);
    }
}
