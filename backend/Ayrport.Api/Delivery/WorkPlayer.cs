using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Asks;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Format;
using Ayrport.Infrastructure.Database;
using Ayrport.Infrastructure.Works;
using Jagveer.Platform.Contracts.Problems;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Delivery;

/// <inheritdoc cref="IWorkPlayer"/>
/// <remarks>
/// Whether it is right as a file, the format's own check says here. It is played by an isolated worker, recipe <c>play-v1</c>, with what
/// <c>ayrport test</c> does: a work is a stranger's code, also when a model wrote it.
/// </remarks>
internal sealed class WorkPlayer(AyrportDbContext db, BuildGateway gateway, BuildInput input, BuildTurns turns, TimeProvider clock, ILogger<WorkPlayer> log) : IWorkPlayer
{
    private const string Recipe = "play-v1", Test = "test.json", Report = "report.json";
    private const int MaxReport = 8 * 1024 * 1024;

    /// <summary>How long one that nobody gave a route is tried, on each screen.</summary>
    private const int Seconds = 45;

    /// <summary>How long it waits for a free worker and the person's turn. With the longest test it is shorter than <see cref="AskRun.StepTime"/>.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(3), Pause = TimeSpan.FromSeconds(2);

    public bool Plays => gateway.Enabled;

    public async Task<string?> RefusalAsync(Guid workId, JsonElement project, CancellationToken ct = default)
    {
        if (!WorkProject.Ready(project)) return "The project needs an ayr.json and the work's own files.";
        var stored = (await db.WorkDraftFiles.AsNoTracking().Where(file => file.WorkId == workId && file.Stored)
            .Select(file => new { file.Sha256, file.Bytes }).ToListAsync(ct)).DistinctBy(file => file.Sha256).ToDictionary(file => file.Sha256, file => file.Bytes);
        var parts = ProjectParts.Of(project, (path, sha256) =>
            new AyrPart(path, _ => throw new InvalidOperationException("Its size is known.")) { Known = (stored.GetValueOrDefault(sha256, 1), sha256) });
        ProjectParts.LeaveOutMakers(parts, WorkProject.Text(project, WorkProject.Contents)!, workId);
        try
        {
            await AyrPack.CheckAsync(parts, ct);
            return null;
        }
        catch (AyrException error) { return ProjectParts.Refusal(error).Message; }
    }

    public async Task<IReadOnlyList<PlayedScreen>?> PlayAsync(string subject, Guid workId, JsonElement project, CancellationToken ct = default)
    {
        if (!Plays) return null;
        try
        {
            await using var archive = BuildGateway.Scratch();
            var test = JsonSerializer.SerializeToElement(new { text = Order(project) });
            if (!await input.WriteAsync(archive, workId, WorkProject.Files(project).Where(file => !file.Path.StartsWith(WorkProject.Source, StringComparison.Ordinal))
                    .Select(file => ("work/" + file.Path, file.File)).Append((Test, test)), ct)) return null;
            for (var until = clock.GetUtcNow() + Patience; ; await Task.Delay(Pause, clock, ct))
            {
                // Counted by itself: what a person has built takes nothing from it.
                using var turn = turns.Begin("play " + subject, out var refusal);
                if (turn is null)
                {
                    if (clock.GetUtcNow() < until) continue;
                    log.LogInformation("A work isn't played: {Reason}", refusal);
                    return null;
                }
                using var reply = await gateway.SendAsync(Recipe, archive, ct);
                if (reply.StatusCode == HttpStatusCode.TooManyRequests && clock.GetUtcNow() < until) continue;
                if (BuildGateway.IsArchive(reply) && reply.Content.Headers.ContentLength <= MaxReport) return await ReadAsync(reply, ct);
                log.LogWarning("The worker that plays a work answered {Status}", (int)reply.StatusCode);
                return null;
            }
        }
        catch (Exception error) when (!ct.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or JsonException or RuleException)
        {
            // Nothing of the work itself is in these.
            log.LogWarning("A work couldn't be played: {Error}", error.GetType().Name);
            return null;
        }
    }

    /// <summary>The route that the project says goes through it. One that can't be read, the worker says.</summary>
    private static string Order(JsonElement project)
    {
        JsonNode? route = null;
        try { route = WorkProject.Text(project, AskProject.Route) is { } text ? JsonNode.Parse(text) : null; }
        catch (JsonException) { }
        return new JsonObject { ["route"] = route, ["seconds"] = Seconds }.ToJsonString();
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Played(IReadOnlyList<Run> Runs);
    private sealed record Run(string Screen, string? Preview, string Played, bool Started, Finished? Finished, IReadOnlyList<Problem>? Problems, IReadOnlyList<Picture>? Pictures);
    private sealed record Finished(string? Result);
    private sealed record Problem(string Kind, string Severity, string Text, string? Rule, string? File, int? Line);
    private sealed record Picture(string? Name, string? Text);

    private static async Task<IReadOnlyList<PlayedScreen>> ReadAsync(HttpResponseMessage reply, CancellationToken ct)
    {
        using var body = new MemoryStream();
        await reply.Content.CopyToAsync(body, ct);
        using var archive = new ZipArchive(body, ZipArchiveMode.Read);
        if (archive.GetEntry(Report) is not { Length: <= MaxReport } entry) throw new InvalidDataException();
        await using var stream = await entry.OpenAsync(ct);
        return Read(await JsonSerializer.DeserializeAsync<Played>(stream, Json, ct) ?? throw new InvalidDataException());
    }

    /// <summary>The report in a few words. The work can have written any of them, so they stay text and short.</summary>
    internal static IReadOnlyList<PlayedScreen> Read(string report) => Read(JsonSerializer.Deserialize<Played>(report, Json)!);

    private static IReadOnlyList<PlayedScreen> Read(Played report) =>
        [.. report.Runs.GroupBy(run => run.Screen == "wide" ? "wide" : "phone").Select(runs =>
        {
            var whole = runs.FirstOrDefault(run => run is { Preview: null, Played: not "again" }) ?? throw new InvalidDataException();
            return new PlayedScreen(runs.Key, whole.Started, Cut(whole.Finished?.Result, 20),
                [.. runs.SelectMany(run => (run.Problems ?? []).Where(problem => problem.Severity == "error" && (problem.Kind != "end" || run != whole))
                    .Select(problem => Said(run, problem))).Distinct().Take(20)],
                [.. (whole.Pictures ?? []).TakeLast(8).Select(picture => Cut($"{picture.Name}: {picture.Text}", 300)!)]);
        })];

    private static string Said(Run run, Problem problem) =>
        (run.Preview is { } preview ? $"The preview “{Cut(preview, 64)}”: " : run.Played == "again" ? "Opened again with what it saved: " : "") + Cut(problem.Text, 500) +
        (problem.File is { } file ? $" ({Cut(file, 200)}{(problem.Line is { } line ? $":{line}" : "")})" : "") + (problem.Rule is { } rule ? $" [{Cut(rule, 20)}]" : "");

    private static string? Cut(string? text, int most) => text is null || text.Length <= most ? text : text[..(most - 1)] + "…";
}
