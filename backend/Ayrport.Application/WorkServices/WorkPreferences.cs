using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ayrport.Application.Common;
using MediatR;

namespace Ayrport.Application.WorkServices;

/// <summary>A player's preferences for a work: small, flat settings, separate from saves and shared by preview.</summary>
public sealed record WorkPreferencesView([property: JsonConverter(typeof(WorkJsonConverter))] JsonElement Data,
    long Revision, DateTimeOffset? UpdatedAt);

public static partial class WorkPreferences
{
    public const int MaximumKeys = 32;
    public const int MaximumBytes = 4096;

    public static WorkServiceException Invalid() => new(400, "invalid-preferences",
        "Preferences must have at most 32 named scalar settings and fit within 4 KiB.");

    /// <summary>
    /// A patch's settings by name: at most <see cref="MaximumKeys"/> named booleans, finite numbers, strings of up to
    /// 128 UTF-16 code units, or nulls (which remove a setting), within <see cref="MaximumBytes"/>.
    /// </summary>
    public static Dictionary<string, JsonElement> ValidatePatch(JsonElement patch)
    {
        if (patch.ValueKind != JsonValueKind.Object || Encoding.UTF8.GetByteCount(patch.GetRawText()) > MaximumBytes)
            throw Invalid();
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var entry in patch.EnumerateObject())
        {
            if (!Name().IsMatch(entry.Name) || entry.Name is "constructor" or "prototype" ||
                !values.TryAdd(entry.Name, entry.Value.Clone()) || values.Count > MaximumKeys)
                throw Invalid();
            var valid = entry.Value.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.True or JsonValueKind.False => true,
                JsonValueKind.String => WorkJson.TextLength(entry.Value) <= 128,
                JsonValueKind.Number => entry.Value.TryGetDouble(out var number) && double.IsFinite(number),
                _ => false
            };
            if (!valid)
                throw Invalid();
        }
        return values;
    }

    /// <summary>
    /// The settings after <paramref name="changes"/> (a null removes one), or <see cref="Invalid"/> when the merged
    /// settings break the limits.
    /// </summary>
    public static JsonElement Merge(JsonElement current, IReadOnlyDictionary<string, JsonElement> changes)
    {
        var data = current.ValueKind == JsonValueKind.Object
            ? current.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal)
            : new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (key, value) in changes)
            if (value.ValueKind == JsonValueKind.Null)
                data.Remove(key);
            else
                data[key] = value;
        using var text = new MemoryStream();
        using (var writer = new Utf8JsonWriter(text))
        {
            writer.WriteStartObject();
            foreach (var (key, value) in data)
            {
                writer.WritePropertyName(key);
                WorkJson.Write(writer, value);
            }
            writer.WriteEndObject();
        }
        if (data.Count > MaximumKeys || text.Length > MaximumBytes)
            throw Invalid();
        return JsonElement.Parse(text.GetBuffer().AsSpan(0, (int)text.Length));
    }

    /// <summary>Two settings objects have the same settings with the same values, in any order.</summary>
    public static bool Same(JsonElement one, JsonElement other) =>
        one.GetPropertyCount() == other.GetPropertyCount() && one.EnumerateObject().All(setting =>
            other.TryGetProperty(setting.Name, out var value) && value.ValueKind == setting.Value.ValueKind &&
            (value.ValueKind == JsonValueKind.Number
                ? JsonElement.DeepEquals(value, setting.Value)
                : value.GetRawText() == setting.Value.GetRawText()));

    [GeneratedRegex("\\A[A-Za-z][A-Za-z0-9_-]{0,31}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}

public interface IWorkPreferencesStore
{
    /// <summary>The player's preferences for the work; an empty object at revision 0 when they have none.</summary>
    Task<WorkPreferencesView> LoadAsync(Guid workId, string subject, CancellationToken ct = default);

    /// <summary>
    /// Applies <paramref name="merge"/> to the player's current settings and stores the result as the next revision,
    /// unless it changes nothing (then the current view, revision and time unchanged). Reading and writing are one
    /// step for the player and work across API replicas, so concurrent patches of distinct keys both stay.
    /// </summary>
    Task<WorkPreferencesView> UpdateAsync(Guid workId, string subject, Func<JsonElement, JsonElement> merge,
        DateTimeOffset now, CancellationToken ct = default);
}

/// <summary><c>loadPreferences</c>: the player's preferences for the work (shared by its preview).</summary>
public sealed record LoadPreferencesQuery(WorkServiceCaller Caller) : IRequest<WorkPreferencesView>;

public sealed class LoadPreferencesQueryHandler(IWorkPreferencesStore store)
    : IRequestHandler<LoadPreferencesQuery, WorkPreferencesView>
{
    public Task<WorkPreferencesView> Handle(LoadPreferencesQuery request, CancellationToken cancellationToken) =>
        store.LoadAsync(request.Caller.WorkId, request.Caller.Subject, cancellationToken);
}

/// <summary><c>updatePreferences</c>: merges a checked patch into the player's preferences.</summary>
public sealed record UpdatePreferencesCommand(WorkServiceCaller Caller, IReadOnlyDictionary<string, JsonElement> Changes)
    : IRequest<WorkPreferencesView>;

public sealed class UpdatePreferencesCommandHandler(IWorkPreferencesStore store, TimeProvider clock)
    : IRequestHandler<UpdatePreferencesCommand, WorkPreferencesView>
{
    public Task<WorkPreferencesView> Handle(UpdatePreferencesCommand request, CancellationToken cancellationToken) =>
        store.UpdateAsync(request.Caller.WorkId, request.Caller.Subject,
            current => WorkPreferences.Merge(current, request.Changes), clock.GetUtcNow(), cancellationToken);
}
