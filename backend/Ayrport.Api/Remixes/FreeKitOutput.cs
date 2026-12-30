using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.Remixes;

/// <summary>
/// Rebuild the free kit's served files from trusted pins and the immutable project. The isolated processor
/// already verified the file hashes. ZIP metadata and client declarations are not proof of authorship.
/// </summary>
internal static class FreeKitOutput
{
    internal static bool Matches(ProjectSourceRecord source, IEnumerable<ProcessedFile> files)
    {
        if (Encoding.UTF8.GetByteCount(source.Content) > WorkDrafts.MaxBytes ||
            source.InputSha256 != Hash(source.Content)) return false;
        try
        {
            var project = JsonSerializer.Deserialize<JsonElement>(source.Content);
            if (GameProject.CompilerFor(project) is not ("lantern-v1" or "ember-v1") ||
                source.Compiler != project.GetProperty("kit").GetString() + "/free") return false;
            var required = Rebuild(project);
            foreach (var file in files)
                if (!required.Remove(file.Path, out var digest) || file.Sha256 != digest) return false;
            return required.Count == 0;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static Dictionary<string, string> Rebuild(JsonElement project)
    {
        var challenge = project.GetProperty("challenge");
        var selected = challenge.GetProperty("level").GetString();
        var room = project.GetProperty("levels").EnumerateArray().First(l => l.GetProperty("id").GetString() == selected);
        var demo = project.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
        demo["levels"] = JsonSerializer.SerializeToElement(new[] { room });
        var data = Stable(JsonSerializer.SerializeToElement(new { project, demo, standalone = false }))
            .Replace("<", "\\u003c", StringComparison.Ordinal);
        var descriptor = new
        {
            slug = challenge.GetProperty("slug"),
            title = room.GetProperty("name"),
            objective = challenge.GetProperty("objective"),
            durationSeconds = challenge.GetProperty("seconds")
        };
        var manifest = new
        {
            schemaVersion = 2, runtime = "web", entrypoint = "index.html", engine = "vanilla-js",
            gamelets = new[] { descriptor }
        };
        var files = KitPins.Files(project.GetProperty("kit").GetString()!);
        files["ayrport-game.json"] = Hash(Stable(JsonSerializer.SerializeToElement(manifest)));
        files["index.html"] = Hash(KitPins.Template.Replace("__KIT_DATA__", data, StringComparison.Ordinal));
        return files;
    }

    // Mirror kit-package.ts after validation. These schemas allow safe integers and strings without controls.
    private static string Stable(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(',', value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => Quote(p.Name) + ":" + Stable(p.Value))) + "}",
        JsonValueKind.Array => "[" + string.Join(',', value.EnumerateArray().Select(Stable)) + "]",
        JsonValueKind.String => Quote(value.GetString()!),
        JsonValueKind.Number => value.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => value.GetRawText()
    };

    private static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
