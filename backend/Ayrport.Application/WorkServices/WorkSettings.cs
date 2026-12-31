using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ayrport.Application.Common;
using MediatR;

namespace Ayrport.Application.WorkServices;

/// <summary>A player's settings in a title: small values that all their windows and devices share.</summary>
public sealed record SettingsView(JsonElement Settings);

public static partial class WorkSettings
{
    public const int MaxKeys = 32;
    public const int MaxBytes = 4096;
    public const int MaxText = 128;

    // Sizes are those of the shortest form, which escapes only what it has to. Nobody puts this into a page.
    private static readonly JsonSerializerOptions Short = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The changes by name. A null removes a setting.</summary>
    public static IReadOnlyDictionary<string, JsonElement> ReadChanges(JsonElement changes)
    {
        if (changes.ValueKind != JsonValueKind.Object) throw WorkServiceRequests.Invalid("\"changes\" is an object.");
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var change in changes.EnumerateObject())
        {
            if (!Name().IsMatch(change.Name))
                throw WorkServiceRequests.Invalid("The name of a setting begins with a letter and has up to 32 letters, digits, _ or -.");
            if (!(change.Value.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.True or JsonValueKind.False => true,
                JsonValueKind.String => WorkJson.Characters(change.Value.GetString()!) <= MaxText,
                JsonValueKind.Number => change.Value.TryGetDouble(out var number) && double.IsFinite(number),
                _ => false
            }))
                throw WorkServiceRequests.Invalid($"A setting is true, false, a number or a text of up to {MaxText} characters.");
            values[change.Name] = change.Value.Clone();
        }
        return values;
    }

    /// <summary>The settings after <paramref name="changes"/>: all of them, or none when there would be too many.</summary>
    public static string Merge(string current, IReadOnlyDictionary<string, JsonElement> changes)
    {
        var settings = JsonElement.Parse(current).EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        foreach (var (key, value) in changes)
            if (value.ValueKind == JsonValueKind.Null) settings.Remove(key);
            else settings[key] = value;
        var merged = JsonSerializer.Serialize(settings, Short);
        return settings.Count <= MaxKeys && Encoding.UTF8.GetByteCount(merged) <= MaxBytes ? merged
            : throw new WorkServiceException(ServiceErrors.TooLarge, $"A work has up to {MaxKeys} settings with {MaxBytes / 1024} KiB of JSON.");
    }

    [GeneratedRegex("\\A[A-Za-z][A-Za-z0-9_-]{0,31}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}

public interface IWorkSettingsStore
{
    /// <summary>The player's settings in the title as a JSON object, an empty one when they have none.</summary>
    Task<string> LoadAsync(Guid workId, string subject, CancellationToken ct = default);

    /// <summary>
    /// Stores what <paramref name="merge"/> makes of the current settings, and answers it. Reading and writing are one step for
    /// the player and the title, so changes of other keys that come at the same time stay.
    /// </summary>
    Task<string> UpdateAsync(Guid workId, string subject, Func<string, string> merge, DateTimeOffset now, CancellationToken ct = default);
}

public sealed record LoadSettingsQuery(WorkServiceCaller Caller) : IRequest<SettingsView>;
public sealed record UpdateSettingsCommand(WorkServiceCaller Caller, IReadOnlyDictionary<string, JsonElement> Changes)
    : IRequest<SettingsView>;

public sealed class WorkSettingsHandler(IWorkSettingsStore store, TimeProvider clock)
    : IRequestHandler<LoadSettingsQuery, SettingsView>, IRequestHandler<UpdateSettingsCommand, SettingsView>
{
    public async Task<SettingsView> Handle(LoadSettingsQuery request, CancellationToken ct) =>
        new(JsonElement.Parse(await store.LoadAsync(request.Caller.WorkId, request.Caller.Subject, ct)));

    public async Task<SettingsView> Handle(UpdateSettingsCommand request, CancellationToken ct) =>
        new(JsonElement.Parse(await store.UpdateAsync(request.Caller.WorkId, request.Caller.Subject,
            current => WorkSettings.Merge(current, request.Changes), clock.GetUtcNow(), ct)));
}
