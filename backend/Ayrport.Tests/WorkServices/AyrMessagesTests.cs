using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.WorkServices;

/// <summary>
/// The conversations of the format's own test collection (test/fixtures/ayr-format/messages.json): the services give every request the
/// answer that every compatible player gives. The app's player answers the rest: greetings, messages of a wrong form and values that JSON
/// doesn't have.
/// </summary>
public sealed class AyrMessagesTests
{
    private const string Version = "1.2.0";
    private static readonly JsonNode Collection =
        JsonNode.Parse(File.ReadAllBytes(Path.Combine(Repository.Root, "test", "fixtures", "ayr-format", "messages.json")))!;

    [PostgresFact]
    public async Task Every_request_gets_an_expected_answer()
    {
        await using var people = await TeamPeople.CreateAsync();
        var player = people.As("player");
        var team = people.Accounts.Team("makers", "maker");
        people.Accounts.Publish(team);
        var (count, wrong) = (0, new List<string>());
        var tests = Collection["tests"]!.AsArray().OfType<JsonNode>();
        foreach (var test in tests.Where(test => test["for"]!.GetValue<string>() == "player" && test["preview"] is null))
        {
            // One of its own for each, which has nothing of the person yet.
            Guid work;
            await using (var db = people.Db())
                work = await PlayableWorks.SeedAsync(db, team, WorkAudience.Public, change: says => says with
                {
                    Version = Version, Uses = List<string>("uses"), Boards = List<WorkBoard>("boards"),
                    Achievements = List<WorkAchievement>("achievements")
                });
            var talk = new Conversation(player, work);
            var steps = test["steps"]!.AsArray().OfType<JsonNode>();
            foreach (var step in steps.SelectMany(step => step["together"] is JsonArray all ? all.OfType<JsonNode>() : [step]))
            {
                if (!Conversation.CanAsk(step)) continue;
                count++;
                if (await talk.AskAsync(step) is { } answer)
                    wrong.Add($"{test["id"]}: {Short(step.ToJsonString(Conversation.Readable))} got {Short(answer)}");
            }
        }
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
        Assert.True(count > 200, $"{count} requests");
    }

    private static List<T> List<T>(string name) => Collection["list"]![name].Deserialize<List<T>>(WorkContents.Json)!;

    private static string Short(string text) => text.Length > 300 ? text[..300] : text;

    /// <summary>One conversation, with the revisions and times that it was told.</summary>
    private sealed class Conversation(HttpClient player, Guid work)
    {
        public static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        // What the words of the collection stand for, as JSON.
        private static readonly Dictionary<string, Func<string>> Made = new()
        {
            ["<half a moon>"] = () => """ "\ud83c" """,
            ["<an object with half a moon as a name>"] = () => """{"\ud83c":1}""",
            ["<names of JavaScript>"] = () =>
                """{"__proto__":{"a":1},"constructor":2,"hasOwnProperty":3,"toString":4,"length":5,"0":6}""",
            ["<60 deep>"] = () => new string('[', 60) + new string(']', 60),
            ["<2,000 deep>"] = () => new string('[', 2000) + new string(']', 2000),
            ["<1 MiB>"] = () => $"\"{new string('a', 1024 * 1024 - 2)}\"",
            ["<1 MiB of moons>"] = () => $"\"{string.Concat(Enumerable.Repeat("🌙", (1024 * 1024 - 4) / 4))}aa\"",
            ["<4 MiB>"] = () => $"\"{new string('a', 4 * 1024 * 1024 - 2)}\"",
            ["<32 settings>"] = () =>
            {
                var all = Enumerable.Range(0, 32).ToDictionary(i => $"k{i:D31}", _ => new string('a', 90));
                all[$"k{31:D31}"] = new string('a', 90 + 4096 - JsonSerializer.Serialize(all).Length);
                return JsonSerializer.Serialize(all);
            },
            ["<revision never>"] = () => "9007199254740991"
        };

        private static readonly string[] NotJson = ["<NaN>", "<Infinity>", "<an object with undefined>", "<a list with a hole>", "<a date>",
            "<a map>", "<bytes>", "<a loop>", "<a BigInt>"];

        private readonly Dictionary<string, JsonElement> known = [];
        private readonly Dictionary<string, string> revisions = [];
        private JsonElement settings = JsonElement.Parse("{}");

        public static bool CanAsk(JsonNode step) => step["ask"] is not null &&
            !NotJson.Any(word => step["with"]!.ToJsonString(Readable).Contains($"\"{word}\"", StringComparison.Ordinal));

        /// <summary>The answer when it is a wrong one.</summary>
        public async Task<string?> AskAsync(JsonNode step)
        {
            var with = step["with"]!.DeepClone();
            var slot = (with["slot"] as JsonValue)?.ToString() ?? "";
            foreach (var name in with.AsObject().Where(member => member.Value?.ToString() == "<undefined>").Select(member => member.Key)
                         .ToList())
                with.AsObject().Remove(name);
            var json = $$"""{"service":{{step["ask"]!.ToJsonString()}},"with":{{with.ToJsonString(Readable)}}}""";
            foreach (var (word, value) in Made.Where(made => json.Contains($"\"{made.Key}\"", StringComparison.Ordinal)))
                json = json.Replace($"\"{word}\"", value(), StringComparison.Ordinal);
            foreach (var (word, value) in known) json = json.Replace($"\"{word}\"", value.GetRawText(), StringComparison.Ordinal);
            json = json.Replace("\"<revision>\"", revisions.GetValueOrDefault(slot, "null"), StringComparison.Ordinal)
                .Replace("\"<no settings>\"", JsonSerializer.Serialize(
                    settings.EnumerateObject().ToDictionary(one => one.Name, _ => (string?)null)),
                    StringComparison.Ordinal);

            for (var times = step["times"]?.GetValue<int>() ?? 1; times > 0; times--)
            {
                var (result, error) = await player.RequestAsync(work, json);
                if (result is { ValueKind: JsonValueKind.Object } answer)
                {
                    if (answer.TryGetProperty("revision", out var revision)) revisions[slot] = revision.GetRawText();
                    if (answer.TryGetProperty("settings", out var all)) settings = all;
                }
                var right = error is null ? step["error"] is null && Fits(result!.Value, step["result"], step["exact"] is not null)
                    : error == step["error"]?.GetValue<string>() ||
                      step["or"]?.AsArray().Any(one => one!.GetValue<string>() == error) == true;
                if (!right) return error ?? result.ToString();
            }
            return null;
        }

        /// <summary>An object can have more members than the wanted one, unless it is exact.</summary>
        private bool Fits(JsonElement found, JsonNode? wanted, bool exact)
        {
            switch (wanted)
            {
                case JsonArray list when list.FirstOrDefault()?.ToString() == "<these, in any order>":
                    return found.ValueKind == JsonValueKind.Array &&
                        list.Skip(1).All(one => found.EnumerateArray().Any(other => Fits(other, one, exact)));
                case JsonArray list:
                    return found.ValueKind == JsonValueKind.Array && found.GetArrayLength() == list.Count &&
                        found.EnumerateArray().Zip(list).All(pair => Fits(pair.First, pair.Second, exact));
                case JsonObject members:
                    // The data of a save is one value, and is the same or isn't.
                    return found.ValueKind == JsonValueKind.Object && members.All(member => found.TryGetProperty(member.Key, out var value)
                            ? Fits(value, member.Value, exact || member.Key == "data") : member.Value?.ToString() == "<undefined>") &&
                        (!exact || members.Count == 1 && members.ContainsKey("data") || found.EnumerateObject().Count() == members.Count);
            }
            var word = wanted?.GetValueKind() == JsonValueKind.String ? wanted.GetValue<string>() : null;
            if (word is not null && Made.TryGetValue(word, out var made)) return JsonElement.DeepEquals(found, JsonElement.Parse(made()));
            switch (word)
            {
                case "<version>": return found.GetString() == Version;
                case "<number>": return found.TryGetInt64(out _);
                case "<text or null>": return found.ValueKind is JsonValueKind.Null or JsonValueKind.String;
                case "<time>": return found.TryGetDateTimeOffset(out _);
                case not null when word.StartsWith("<revision ", StringComparison.Ordinal) ||
                                  word.StartsWith("<time ", StringComparison.Ordinal):
                    if (known.TryGetValue(word, out var before)) return JsonElement.DeepEquals(found, before);
                    known[word] = found;
                    return word[1] == 't' ? found.TryGetDateTimeOffset(out _) : found.TryGetInt64(out var revision) && known
                        .Where(one => one.Key != word && one.Key[1] == 'r').All(one => one.Value.GetInt64() < revision);
                default: return JsonElement.DeepEquals(found, JsonSerializer.SerializeToElement(wanted));
            }
        }
    }
}
