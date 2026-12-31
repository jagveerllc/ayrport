using System.Text;
using System.Text.Json;
using Ayrport.Application.Ai;
using Ayrport.Application.Works;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Ai;
using Microsoft.Extensions.Logging;

namespace Ayrport.Application.Asks;

/// <summary>
/// One ask from its first question to its end: the model writes, the result is checked and played, and the model repairs its own mistakes, at
/// most twice. All its questions are one bill (<see cref="AiBill"/>), which is charged once the result is stored: what fails on the way costs
/// nothing, whatever the model had answered. The draft isn't touched: the person's page takes the change over.
/// </summary>
public sealed class AskRun(AiRequests ai, AskMedia media, IWorkPlayer player, IAskStore asks, TimeProvider clock, ILogger<AskRun> log)
{
    public const int MostRepairs = 2;

    /// <summary>Longer than any single step takes.</summary>
    public static readonly TimeSpan StepTime = TimeSpan.FromMinutes(7);

    private sealed class EndedException : Exception;

    private readonly AiBill bill = new();

    /// <summary>What was on the bill at the last step, which is what the person sees.</summary>
    private long reached;

    public async Task RunAsync(AskOrder order, CancellationToken ct)
    {
        await using var _ = bill;
        try
        {
            var before = new AskProject(order.Project);
            var result = order.Kind switch
            {
                AskKind.Picture or AskKind.Voice => await MediaAsync(order, ct),
                AskKind.Plan => await PlanAsync(order, before, ct),
                AskKind.Make => await MakeAsync(order, before, ct),
                _ => await ChangeAsync(order, before, ct)
            };
            if (await asks.ReadyAsync(order.Id, result, bill.Units, CancellationToken.None)) bill.Charge();
            else await StoppedAsync();
        }
        catch (EndedException) { await StoppedAsync(); }
        catch (ProblemException problem) { await FailAsync(problem.Code, problem.Message); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { await FailAsync("interrupted", Interrupted); }
        catch (Exception error)
        {
            log.LogError(error, "Ask {Ask} ended without a result", order.Id);
            await FailAsync("failed", "Something went wrong here, and nothing was changed. Try again.");
        }

        Task FailAsync(string code, string reason) => asks.FailAsync(order.Id, code, reason, CancellationToken.None);

        // Who stops it pays for what the model had answered by then, and not for the answer that it was still writing.
        async Task StoppedAsync()
        {
            if (await asks.StoppedAsync(order.Id, CancellationToken.None)) bill.Charge(reached);
        }
    }

    public const string Interrupted = "This was interrupted, and nothing was changed. Try again.";

    private async Task<AskResult> MediaAsync(AskOrder order, CancellationToken ct)
    {
        await GoOnAsync();
        var (note, made) = order.Kind == AskKind.Picture ? await media.DrawAsync(order, bill, GoOnAsync, ct) : await media.SpeakAsync(order, bill, GoOnAsync, ct);
        return new(note, null, [], null, made);

        Task GoOnAsync() => StepAsync(order, AskStep.Writing, ct);
    }

    private async Task<AskResult> PlanAsync(AskOrder order, AskProject before, CancellationToken ct)
    {
        var answer = await AskAsync(order, AskStep.Writing, _ => AskPrompts.Plan(order.Model, new AskPrompts.Parts()
            .Add("request", order.Brief).Add("plan", PlanOf(before)).Media(before).Add("earlier requests", Earlier(order))),
            answer => AskPrompts.ReadPlan(answer), ct);
        // It says why it plans nothing.
        if (answer.Plan.Length == 0) return new(answer.Note, null, [], null);
        var after = before.WithFiles([KeyValuePair.Create(AskProject.Plan, answer.Plan)], answer.Describe);
        return new(answer.Note, answer.Question, AskProject.Between(before, after), null);
    }

    private async Task<AskResult> MakeAsync(AskOrder order, AskProject before, CancellationToken ct)
    {
        AskProject? after = null;
        var plan = PlanOf(before);
        var answer = await AskAsync(order, AskStep.Writing, misfit => AskPrompts.Make(order.Model, new AskPrompts.Parts()
            .Add("request", order.Brief.Length > 0 ? order.Brief : "Make the work of the plan.").Add("plan", plan).Media(before)
            .Files(Readable(before).Where(file => file.Key != AskProject.Plan && !Blank(file.Value))).Add("mistake in your last answer", misfit)),
            answer =>
            {
                var read = AskPrompts.ReadMake(answer);
                after = read is { Files.Count: > 0 } ? before.WithFiles(read.Files, read.Describe) : null;
                return read;
            }, ct);
        if (after is null) return new(answer.Note, null, [], null);
        var (project, test) = await RepairAsync(order, before, after, answer.Note, plan, null, ct);
        return new(answer.Note, null, AskProject.Between(before, project), test);
    }

    private async Task<AskResult> ChangeAsync(AskOrder order, AskProject before, CancellationToken ct)
    {
        var read = await PickAsync(order, before, ct);
        AskProject? after = null;
        var answer = await AskAsync(order, AskStep.Writing, misfit => AskPrompts.Change(order.Model, Parts(order, before, read)
            .Add("mistake in your last answer", misfit), repair: false),
            answer =>
            {
                var change = AskPrompts.ReadChange(answer);
                after = change is { Edits.Count: > 0 } ? before.With(change.Edits) : null;
                return change;
            }, ct);
        if (after is null) return new(answer.Note, null, [], null);
        var (project, test) = await RepairAsync(order, before, after, answer.Note, null, read, ct);
        return new(answer.Note.Length > 0 ? answer.Note : "Done.", null, AskProject.Between(before, project), test);
    }

    /// <summary>The files that the model reads whole. In a large project it says itself which ones it needs.</summary>
    private async Task<IReadOnlySet<string>?> PickAsync(AskOrder order, AskProject project, CancellationToken ct)
    {
        var files = Readable(project).ToDictionary(file => file.Key, file => file.Value.Length, StringComparer.Ordinal);
        if (files.Values.Sum() <= AskPrompts.ReadsAll) return null;
        var list = string.Join('\n', Readable(project).Select(file => $"{file.Key} ({file.Value.Length} characters): {FirstWords(file.Value)}"));
        var wanted = await AskAsync(order, AskStep.Writing, _ => AskPrompts.Pick(order.Model, Asked(new AskPrompts.Parts(), order).Add("files", list)),
            AskPrompts.ReadPaths, ct);
        var (read, left) = (new HashSet<string>(StringComparer.Ordinal), AskPrompts.ReadsPicked);
        foreach (var path in new[] { WorkProject.Contents, order.Open?.Path }.Concat(wanted).OfType<string>())
            if (files.TryGetValue(path, out var length) && length <= left && read.Add(path)) left -= length;
        return read;

        static string FirstWords(string text)
        {
            var words = string.Join(' ', text.AsSpan(0, Math.Min(text.Length, 400)).ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return words.Length > 160 ? words[..160] : words;
        }
    }

    private static AskPrompts.Parts Asked(AskPrompts.Parts parts, AskOrder order) => parts.Add("request", order.Brief)
        .Add("where the person points", order.Point is { } point
            ? $"{Math.Round(point.X)}% from the left and {Math.Round(point.Y)}% from the top of the screen of a {(point.Screen == "phone" ? "phone" : "computer")}" : null)
        .Add("the file that the person has open", order.Open is not { } open ? null
            : open.Path + (open is { From: { } from, To: { } to } ? from == to ? $", line {from}" : $", lines {from} to {to}" : ""))
        .Add("earlier requests", Earlier(order));

    private static AskPrompts.Parts Parts(AskOrder order, AskProject project, IReadOnlySet<string>? read)
    {
        var given = Readable(project).Where(file => read?.Contains(file.Key) ?? true).ToArray();
        var names = given.Select(file => file.Key).ToHashSet(StringComparer.Ordinal);
        return Asked(new AskPrompts.Parts(), order).Files(given).Media(project)
            .Add("other files of the work, which you can't read or change here", string.Join('\n', project.Texts.Keys.Concat(project.Others)
                .Where(path => !names.Contains(path) && path != WorkProject.SourceList)), most: 4000);
    }

    /// <summary>A file that looks as if it had a key or a password in it stays here.</summary>
    private static IEnumerable<KeyValuePair<string, string>> Readable(AskProject project) =>
        project.Open.Where(file => !ProviderInputs.Sensitive(file.Value));

    /// <summary>Nothing can be planned or made without the plan that is there, so one with a key in it ends the ask.</summary>
    private static string? PlanOf(AskProject project) => project.Texts.GetValueOrDefault(AskProject.Plan) is { } plan && ProviderInputs.Sensitive(plan)
        ? throw new RuleException(422, "The plan looks as if it had a key or a password in it. Take it out, and ask again.")
        : project.Texts.GetValueOrDefault(AskProject.Plan);

    private static bool Blank(string text) => string.IsNullOrWhiteSpace(text);

    private static string? Earlier(AskOrder order)
    {
        var text = new StringBuilder();
        foreach (var ask in order.Earlier.Where(ask => ask is { State: AskState.Ready, Kind: AskKind.Plan or AskKind.Change }).TakeLast(6))
            text.Append("- The person: ").Append(AskPrompts.Cut(ask.Brief, 300)).Append("\n  You: ").Append(AskPrompts.Cut(ask.Note ?? "", 300))
                .Append(ask.Outcome == AskOutcome.Undone ? " (The person has undone this.)\n" : "\n");
        return text.Length > 0 ? text.ToString() : null;
    }

    /// <summary>
    /// Tests a result, and lets the model repair what the test found. The best one that there was is what the person gets, also when a repair
    /// can't be paid for or fails.
    /// </summary>
    private async Task<(AskProject Project, AskTest? Test)> RepairAsync(AskOrder order, AskProject before, AskProject first, string note, string? plan,
        IReadOnlySet<string>? read, CancellationToken ct)
    {
        if (before.PlaysLike(first) || first.Built) return (first, null);
        Before? was = null;
        // Many works have no end. When the last test of this one saw that already, nothing has to be played to know it.
        var last = order.Kind == AskKind.Change
            ? order.Earlier.LastOrDefault(ask => ask is { Outcome: AskOutcome.Kept, Test.Screens.Count: > 0 })?.Test!.Screens : null;
        var best = (Project: first, Test: await TestAsync(first));
        var repairs = 0;
        while (best.Test.Errors.Count > 0 && repairs < MostRepairs)
        {
            AskProject? next = null;
            var current = best;
            try
            {
                await AskAsync(order, AskStep.Repairing, misfit => AskPrompts.Change(order.Model, Parts(order, current.Project, Reads(current.Project))
                    .Add("plan", plan).Add("what you said about your change", note).Add("test", Report(current.Test), most: 6000).Add("mistake in your last answer", misfit), repair: true),
                    answer =>
                    {
                        var change = AskPrompts.ReadChange(answer);
                        next = change is { Edits.Count: > 0 } ? current.Project.With(change.Edits) : null;
                        return change;
                    }, ct);
            }
            catch (ProblemException problem)
            {
                log.LogInformation("Ask {Ask} ends without its repair ({Code})", order.Id, problem.Code);
                break;
            }
            repairs++;
            if (next is null) break;
            var test = await TestAsync(next);
            if (Weight(test) < Weight(best.Test)) best = (next, test);
        }
        return (best.Project, best.Test with { Repairs = repairs });

        // What it wrote itself it has to read again, also in a project that is too large to be read whole.
        IReadOnlySet<string>? Reads(AskProject project) => read is null ? null
            : read.Concat(AskProject.Between(before, project).Select(file => file.Path)).ToHashSet(StringComparer.Ordinal);

        async Task<AskTest> TestAsync(AskProject project)
        {
            await StepAsync(order, AskStep.Playing, ct);
            var json = project.ToJson();
            if (await player.RefusalAsync(order.WorkId, json, ct) is { } refusal)
            {
                was ??= new(await player.RefusalAsync(order.WorkId, order.Project, ct), null);
                return new([], order.Kind == AskKind.Change && was.Refusal == refusal ? [] : [refusal], 0);
            }
            if (await player.PlayAsync(order.Subject, order.WorkId, json, ct) is not { } screens) return new([], [], 0);
            var errors = Errors(screens, screen => last?.FirstOrDefault(old => old.Screen == screen.Screen) is not { End: null });
            // A first version has to be right. A change has only to leave the work as good as it was.
            if (order.Kind == AskKind.Change && errors.Count > 0)
            {
                if (was is null)
                {
                    // Another play, which takes its own time.
                    await StepAsync(order, AskStep.Playing, ct);
                    was = new(null, await player.RefusalAsync(order.WorkId, order.Project, ct) is null
                        ? await player.PlayAsync(order.Subject, order.WorkId, order.Project, ct) : null);
                }
                var known = was.Screens?.SelectMany(screen => screen.Errors).ToHashSet(StringComparer.Ordinal) ?? [];
                errors = [.. Errors(screens, screen => was.Screens?.Any(old => old.Screen == screen.Screen && old.End is not null) ?? false).Where(error => !known.Contains(error.Text))];
            }
            return new(screens, [.. errors.GroupBy(error => error.Text).Select(error =>
                error.Count() == screens.Count ? error.Key : $"{(error.First().Screen == "phone" ? "On a phone" : "On a computer")}: {error.Key}")], 0);
        }
    }

    private sealed record Before(string? Refusal, IReadOnlyList<PlayedScreen>? Screens);

    /// <param name="ends">Whether the work has to come to its end on this screen.</param>
    private static List<(string Screen, string Text)> Errors(IReadOnlyList<PlayedScreen> screens, Func<PlayedScreen, bool> ends) =>
        [.. screens.SelectMany(screen => screen.Errors.Select(error => (screen.Screen, error))
            .Concat(screen is { Started: true, End: null } && ends(screen) ? [(screen.Screen, NoEnd)] : []))];

    private const string NoEnd = "The test didn't get to the end of the work.";

    /// <summary>How bad it is. One that doesn't start shows less mistakes, and isn't better for it.</summary>
    private static int Weight(AskTest test) => test.Errors.Count + (test.Screens.Count == 0 && test.Errors.Count > 0 ? 100 : 0) +
        test.Screens.Count(screen => !screen.Started) * 20 + test.Screens.Count(screen => screen.End is null) * 3;

    /// <summary>For the model: also what was on the screens, which says how far the test came.</summary>
    private static string Report(AskTest test)
    {
        var text = new StringBuilder();
        foreach (var error in test.Errors.Take(12)) text.Append("- ").AppendLine(error);
        foreach (var screen in test.Screens)
            if (screen.Seen.Count > 0) text.Append("Seen on a ").Append(screen.Screen == "phone" ? "phone" : "computer").Append(": ")
                .AppendLine(JsonSerializer.Serialize(screen.Seen, AskContents.Readable));
        return text.ToString();
    }

    private async Task StepAsync(AskOrder order, AskStep step, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Who stops a picture or a recording gets nothing of it, and pays nothing.
        var units = order.Kind is AskKind.Picture or AskKind.Voice ? 0 : bill.Units;
        if (!await asks.StepAsync(order.Id, step, units, clock.GetUtcNow() + StepTime, ct)) throw new EndedException();
        reached = units;
    }

    /// <summary>One question. When the answer doesn't fit the project, which costs nothing, the model hears why and gets one more try.</summary>
    private async Task<T> AskAsync<T>(AskOrder order, AskStep step, Func<string?, AiRequest> question, Func<JsonElement, T?> read, CancellationToken ct) where T : class
    {
        string? misfit = null;
        for (var again = false; ; again = true)
        {
            await StepAsync(order, step, ct);
            var request = question(misfit);
            misfit = null;
            try
            {
                return await ai.AskAsync(order.Subject, order.WorkspaceId, request, AskPrompts.Input(request), Fits, bill, ct);
            }
            catch (RuleException) when (misfit is not null && !again)
            {
                log.LogInformation("Ask {Ask} gets another try, because an answer didn't fit", order.Id);
            }
        }

        T? Fits(JsonElement answer)
        {
            try { return read(answer); }
            catch (MisfitException reason)
            {
                misfit = reason.Message;
                return null;
            }
        }
    }
}
