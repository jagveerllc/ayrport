using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Application.Works;

namespace Ayrport.Api.Suggestions;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record Selection(string Path, int? Start = null, int? End = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SuggestionRequest(Guid RequestId, Guid Revision, string ReleaseRevision, string Notice,
    string Brief, Selection[] Files);

internal sealed record SelectedText(string Path, string Text, int? Start, int? End);
internal sealed record BrokerRequest(Guid RequestId, Guid Revision, string ReleaseRevision, DateTime ExpiresAt,
    string Brief, SelectedText[] Files, int MaximumTokens, string Provider, string Model, long MaximumMicros);
internal sealed record FileEdit(string Path, string Text);
internal sealed record BrokerReply(Guid RequestId, Guid Revision, string Summary, FileEdit[] Edits,
    long InputTokens, long OutputTokens);

/// <summary>The browser selects paths and ranges, never supplies source to the model. The
/// proposal can replace those exact selections only. It cannot rename, create, execute or publish.</summary>
internal static class AssistantContract
{
    public const int MaximumFiles = 4;
    public const int MaximumCharacters = 16000;
    public const int MaximumTokens = 32768;
    public const int MaximumOutputTokens = 8192;

    // UTF-16 offsets match the text editor. Never send half of an astral character.
    private static bool Boundary(string text, int at) =>
        at >= 0 && at <= text.Length && (at == text.Length || !char.IsLowSurrogate(text[at]));

    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
        { "dist", "node_modules", "AGENTS.md", "opencode.json", "opencode.jsonc" };

    internal static SelectedText[]? Select(JsonElement project, SuggestionRequest request)
    {
        if (request.RequestId == Guid.Empty || request.Revision == Guid.Empty ||
            request.Files is not { Length: > 0 and <= MaximumFiles } ||
            request.Brief is not { Length: > 0 and <= 2000 } brief || string.IsNullOrWhiteSpace(brief) ||
            brief.Contains('\0') || ProviderInputs.Sensitive(brief) || !ArtifactProject.Valid(project)) return null;
        var source = project.GetProperty("files").EnumerateArray().ToDictionary(
            file => file.GetProperty("path").GetString()!, StringComparer.Ordinal);
        var selected = new List<SelectedText>();
        var remaining = MaximumCharacters;
        foreach (var item in request.Files)
        {
            if (item?.Path is not { Length: > 0 and <= 240 } path ||
                path.Split('/').Any(Excluded.Contains) ||
                !source.Remove(path, out var file) || !file.TryGetProperty("text", out var value) ||
                value.GetString() is not { } text || item.Start.HasValue != item.End.HasValue) return null;
            var start = item.Start ?? 0;
            var end = item.End ?? text.Length;
            if (!Boundary(text, start) || !Boundary(text, end) || end <= start || (remaining -= end - start) < 0)
                return null;
            var slice = text[start..end];
            if (ProviderInputs.Sensitive(slice)) return null;
            selected.Add(new(path, slice, item.Start, item.End));
        }
        // Leave room for instructions, file names, schema, completion and model framing.
        if (selected.Sum(f => Encoding.UTF8.GetByteCount(f.Text + f.Path)) + Encoding.UTF8.GetByteCount(brief)
                > MaximumTokens - MaximumOutputTokens - 4096) return null;
        return selected.ToArray();
    }

    internal static bool Valid(BrokerRequest request, BrokerReply reply)
    {
        if (reply.RequestId != request.RequestId || reply.Revision != request.Revision ||
            reply.InputTokens is <= 0 or > MaximumTokens || reply.OutputTokens is <= 0 or > MaximumOutputTokens ||
            reply.InputTokens + reply.OutputTokens > MaximumTokens ||
            reply.Summary is not { Length: > 0 and <= 2000 } || reply.Summary.Contains('\0') ||
            reply.Edits is not { Length: > 0 and <= MaximumFiles }) return false;
        var allowed = request.Files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var remaining = MaximumCharacters;
        foreach (var edit in reply.Edits)
            if (edit?.Path is null || !allowed.Remove(edit.Path) || edit.Text == null || edit.Text.Contains('\0') ||
                (remaining -= edit.Text.Length) < 0) return false;
        return true;
    }
}
