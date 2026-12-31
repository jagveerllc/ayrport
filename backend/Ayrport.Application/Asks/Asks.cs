using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Ai;
using Ayrport.Application.Works;
using Jagveer.Platform.Runtime.Ai;

namespace Ayrport.Application.Asks;

/// <summary>What somebody asks the AI model for in Studio.</summary>
public enum AskKind
{
    /// <summary>From an idea to a few sentences on what the work will be, or another version of them.</summary>
    Plan,

    /// <summary>From the plan to a first version.</summary>
    Make,

    /// <summary>A change to what is there, or a question about it.</summary>
    Change,

    /// <summary>A new picture for the work, or a change to one that it has.</summary>
    Picture,

    /// <summary>A text, read aloud.</summary>
    Voice
}

public enum AskState { Working, Ready, Failed }

public enum AskStep { Writing, Playing, Repairing }

/// <summary>Whether the change of an ask is in the draft. Null in an ask: nobody has taken it over yet.</summary>
public enum AskOutcome { Kept, Undone }

/// <summary>What only the person can say, with answers to choose from.</summary>
public sealed record AskQuestion(string Text, IReadOnlyList<string> Answers);

/// <summary>A place that the person points at, in percent of a screen from its top left. <paramref name="Screen"/> is <c>wide</c> or <c>phone</c>.</summary>
public sealed record AskPoint(string Screen, double X, double Y);

/// <summary>The file that the person has open, and the lines that they selected.</summary>
public sealed record AskOpenFile(string Path, int? From = null, int? To = null);

/// <summary>How a picture should be.</summary>
/// <param name="Shape">One of <see cref="AskMedia.Shapes"/>. A picture that is changed keeps its own.</param>
/// <param name="Clear">Without a background.</param>
/// <param name="Like">Pictures of the work with the same people and things, or in the same style.</param>
/// <param name="Change">The picture of the work that should be another one.</param>
/// <param name="Styles">Three at once, each in a style of its own.</param>
public sealed record AskPicture(string? Shape = null, bool Clear = false, IReadOnlyList<string>? Like = null, string? Change = null, bool Styles = false);

/// <param name="Name">One of <see cref="AskMedia.Voices"/>.</param>
/// <param name="Style">How it speaks, in a few words.</param>
public sealed record AskVoice(string Name, string? Style = null);

/// <summary>
/// A picture or a recording that the model made. It waits among the title's files (<see cref="WorkDrafts.MadeGrace"/>) until the person's page
/// puts it into the work.
/// </summary>
/// <param name="Name">For its name in the work, without a folder.</param>
/// <param name="Description">What the picture shows, for people who can't see it.</param>
/// <param name="Style">Of three in different styles: what this one is called.</param>
/// <param name="Before">The file that it was made from and takes the place of.</param>
/// <param name="Was">What the work said about that one, so that it can come back with it.</param>
public sealed record MadeFile(string Sha256, string Type, long Bytes, string Name, string? Description = null, string? Style = null, string? Before = null, SaidOfFile? Was = null);

/// <param name="File">Its entry in the list of files. Null: there was none.</param>
/// <param name="Alt">What the work said about its cover, when this was it.</param>
public sealed record SaidOfFile(JsonObject? File, string Alt);

/// <summary>How a file changed: lines that came and lines that went.</summary>
public sealed record AskedFile(string Path, int Added, int Removed);

/// <summary>How the work played on one screen.</summary>
/// <param name="End"><c>won</c>, <c>lost</c> or <c>completed</c>, or null when it didn't come to its end.</param>
public sealed record PlayedScreen(string Screen, bool Started, string? End, IReadOnlyList<string> Errors, IReadOnlyList<string> Seen);

/// <summary>What the test of a result says.</summary>
/// <param name="Screens">Empty: nothing was played.</param>
/// <param name="Errors">What is wrong and wasn't wrong before, in sentences for the person.</param>
/// <param name="Repairs">How often the model repaired its own work.</param>
public sealed record AskTest(IReadOnlyList<PlayedScreen> Screens, IReadOnlyList<string> Errors, int Repairs);

/// <summary>An ask with what came of it.</summary>
/// <param name="Code">Of a failed one: the stable code of the problem, and <paramref name="Note"/> has the sentence.</param>
/// <param name="Units">
/// What it is charged, in units of <see cref="AiRequests.Meter"/>. While it works: what the model has answered so far, which is charged when
/// somebody stops it now.
/// </param>
/// <param name="Made">The files of a picture or a voice. Whether they are in the work is only in the draft.</param>
public record Ask(Guid Id, AskKind Kind, AskState State, AskStep? Step, string Brief, string Model, string? Note, string? Code,
    AskQuestion? Question, IReadOnlyList<AskedFile> Files, AskTest? Test, long Units, AskOutcome? Outcome, DateTimeOffset CreatedAt,
    DateTimeOffset? EndedAt, AskPicture? Picture = null, AskVoice? Voice = null, IReadOnlyList<MadeFile>? Made = null);

/// <param name="Changes">The whole text of each file before and after, so that a change can be shown, taken over and undone.</param>
public sealed record AskDetails(Ask Ask, IReadOnlyList<FileChange> Changes);

public sealed record NewAsk(Guid Id, Guid WorkId, string Subject, AskKind Kind, string Brief, string Model, DateTimeOffset CreatedAt,
    DateTimeOffset AliveUntil, AskPicture? Picture = null, AskVoice? Voice = null);

public enum AskStart
{
    Begun,

    /// <summary>The model still works on another one for this title.</summary>
    TitleBusy,

    /// <summary>It works on as many for this person as it may.</summary>
    PersonBusy
}

public sealed record AskResult(string Note, AskQuestion? Question, IReadOnlyList<FileChange> Changes, AskTest? Test, IReadOnlyList<MadeFile>? Made = null);

/// <summary>
/// What people asked the AI model for a title, and what it made of that. It belongs to the draft: its editors read it, and it goes with
/// the title.
/// </summary>
public interface IAskStore
{
    /// <summary>The code of an ask that a person stopped.</summary>
    const string Stopped = "stopped";

    /// <summary>So many are kept of a title. The oldest go first.</summary>
    const int Kept = 50;

    /// <summary>The oldest first.</summary>
    Task<IReadOnlyList<Ask>> ListAsync(Guid workId, CancellationToken ct = default);

    Task<AskDetails?> FindAsync(Guid workId, Guid id, CancellationToken ct = default);

    /// <param name="atOnce">So many the model works on for one person, in all their titles.</param>
    Task<AskStart> StartAsync(NewAsk ask, int atOnce, CancellationToken ct = default);

    /// <summary>
    /// The run goes on with this. Whoever doesn't hear of it before <paramref name="aliveUntil"/> takes it for interrupted. False: somebody
    /// stopped it, somebody took it for interrupted, or it is gone with its title.
    /// </summary>
    /// <param name="units">What the model has answered until now.</param>
    Task<bool> StepAsync(Guid id, AskStep step, long units, DateTimeOffset aliveUntil, CancellationToken ct = default);

    /// <summary>False, and nothing is stored: it had ended before.</summary>
    Task<bool> ReadyAsync(Guid id, AskResult result, long units, CancellationToken ct = default);

    /// <summary>Only while it works. It costs nothing, unless its code is <see cref="Stopped"/>.</summary>
    Task<bool> FailAsync(Guid id, string code, string reason, CancellationToken ct = default);

    /// <summary>Whether a person stopped it, who pays for what the model had answered at its last step. Otherwise it costs nothing.</summary>
    Task<bool> StoppedAsync(Guid id, CancellationToken ct = default);

    /// <summary>False: there is no such change.</summary>
    Task<bool> DecideAsync(Guid workId, Guid id, AskOutcome outcome, CancellationToken ct = default);
}

/// <summary>Tries what the model made, before anybody sees it.</summary>
public interface IWorkPlayer
{
    /// <summary>Whether this installation can play a work by itself.</summary>
    bool Plays { get; }

    /// <summary>What a player would refuse about the project as a file, or null.</summary>
    Task<string?> RefusalAsync(Guid workId, JsonElement project, CancellationToken ct = default);

    /// <summary>
    /// Plays the project on a computer's screen and on a phone's. Null: nothing here can play it, or not now.
    /// </summary>
    /// <param name="subject">Who asked for it. One person can't have all the places where works are played.</param>
    Task<IReadOnlyList<PlayedScreen>?> PlayAsync(string subject, Guid workId, JsonElement project, CancellationToken ct = default);
}

/// <summary>What a run needs. Nothing of it but the brief, and how a picture or a voice should be, is stored.</summary>
public sealed record AskOrder(Guid Id, string Subject, string WorkspaceId, Guid WorkId, AskKind Kind, string Brief, AiModel Model,
    JsonElement Project, AskPoint? Point, AskOpenFile? Open, IReadOnlyList<Ask> Earlier, AskPicture? Picture = null, AskVoice? Voice = null);

/// <summary>Runs asks outside of the request that began them, so that a closed tab loses nothing.</summary>
public interface IAskQueue
{
    void Add(AskOrder order);
}
