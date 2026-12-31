using System.Linq.Expressions;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ayrport.Application.Asks;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Works;

/// <inheritdoc cref="IAskStore"/>
public sealed class AskStore(AyrportDbContext db, TimeProvider clock) : IAskStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>All of it but the texts, which can be large.</summary>
    private static readonly Expression<Func<WorkAskRecord, WorkAskRecord>> WithoutChanges = ask => new()
    {
        Id = ask.Id, WorkId = ask.WorkId, Subject = "", Kind = ask.Kind, State = ask.State, Step = ask.Step, Brief = ask.Brief, Model = ask.Model,
        Note = ask.Note, Code = ask.Code, Question = ask.Question, Files = ask.Files, Test = ask.Test, Units = ask.Units, Outcome = ask.Outcome,
        Picture = ask.Picture, Voice = ask.Voice, Made = ask.Made, CreatedAt = ask.CreatedAt, EndedAt = ask.EndedAt, AliveUntil = ask.AliveUntil
    };

    public async Task<IReadOnlyList<Ask>> ListAsync(Guid workId, CancellationToken ct = default) =>
        [.. (await db.WorkAsks.AsNoTracking().Where(ask => ask.WorkId == workId).OrderBy(ask => ask.CreatedAt).ThenBy(ask => ask.Id)
            .Select(WithoutChanges).ToListAsync(ct)).Select(Read)];

    public async Task<AskDetails?> FindAsync(Guid workId, Guid id, CancellationToken ct = default) =>
        await db.WorkAsks.AsNoTracking().SingleOrDefaultAsync(ask => ask.Id == id && ask.WorkId == workId, ct) is { } found
            ? new(Read(found), Read<FileChange[]>(found.Changes) ?? []) : null;

    public async Task<AskStart> StartAsync(NewAsk ask, int atOnce, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Of two that one person begins at once, the second counts the first.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"asks:" + ask.Subject}, 0))", ct);
        if (await db.WorkAsks.CountAsync(old => old.State == AskState.Working && old.Subject == ask.Subject && old.WorkId != ask.WorkId &&
                old.AliveUntil >= ask.CreatedAt, ct) >= atOnce) return AskStart.PersonBusy;
        // One that nobody works on any more makes room. The rest is up to the index: of two at once for a title, one begins.
        await db.WorkAsks.Where(old => old.WorkId == ask.WorkId && old.State == AskState.Working && old.AliveUntil < ask.CreatedAt)
            .ExecuteUpdateAsync(set => set.SetProperty(old => old.State, AskState.Failed).SetProperty(old => old.Code, "interrupted")
                .SetProperty(old => old.Note, AskRun.Interrupted).SetProperty(old => old.Step, (AskStep?)null).SetProperty(old => old.Units, 0)
                .SetProperty(old => old.EndedAt, ask.CreatedAt), ct);
        var (picture, voice) = (ask.Picture is null ? null : Write(ask.Picture), ask.Voice is null ? null : Write(ask.Voice));
        var begun = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "WorkAsks" ("Id", "WorkId", "Subject", "Kind", "State", "Step", "Brief", "Model", "Picture", "Voice", "Units", "CreatedAt",
                "AliveUntil")
            VALUES ({ask.Id}, {ask.WorkId}, {ask.Subject}, {ask.Kind.ToString()}, {nameof(AskState.Working)}, {nameof(AskStep.Writing)}, {ask.Brief},
                {ask.Model}, {picture}, {voice}, 0, {ask.CreatedAt}, {ask.AliveUntil})
            ON CONFLICT DO NOTHING
            """, ct) == 1;
        if (begun)
            await db.WorkAsks.Where(old => old.WorkId == ask.WorkId).OrderByDescending(old => old.CreatedAt).ThenByDescending(old => old.Id)
                .Skip(IAskStore.Kept).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return begun ? AskStart.Begun : AskStart.TitleBusy;
    }

    public async Task<bool> StepAsync(Guid id, AskStep step, long units, DateTimeOffset aliveUntil, CancellationToken ct = default) =>
        await db.WorkAsks.Where(ask => ask.Id == id && ask.State == AskState.Working).ExecuteUpdateAsync(set => set
            .SetProperty(ask => ask.Step, step).SetProperty(ask => ask.Units, units).SetProperty(ask => ask.AliveUntil, aliveUntil), ct) == 1;

    public async Task<bool> ReadyAsync(Guid id, AskResult result, long units, CancellationToken ct = default)
    {
        var (now, files) = (clock.GetUtcNow(), Write(result.Changes.Select(change => Lines.Compare(change)).ToArray()));
        var (question, changes, test) = (result.Question is null ? null : Write(result.Question), Write(result.Changes), result.Test is null ? null : Write(result.Test));
        var made = result.Made is null ? null : Write(result.Made);
        return await db.WorkAsks.Where(ask => ask.Id == id && ask.State == AskState.Working).ExecuteUpdateAsync(set => set
            .SetProperty(ask => ask.State, AskState.Ready).SetProperty(ask => ask.Made, made).SetProperty(ask => ask.Step, (AskStep?)null).SetProperty(ask => ask.Note, result.Note)
            .SetProperty(ask => ask.Question, question).SetProperty(ask => ask.Files, files).SetProperty(ask => ask.Changes, changes)
            .SetProperty(ask => ask.Test, test).SetProperty(ask => ask.Units, units).SetProperty(ask => ask.EndedAt, now), ct) == 1;
    }

    public async Task<bool> FailAsync(Guid id, string code, string reason, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        return await db.WorkAsks.Where(ask => ask.Id == id && ask.State == AskState.Working).ExecuteUpdateAsync(set => set
            .SetProperty(ask => ask.State, AskState.Failed).SetProperty(ask => ask.Step, (AskStep?)null).SetProperty(ask => ask.Code, code)
            .SetProperty(ask => ask.Units, ask => code == IAskStore.Stopped ? ask.Units : 0).SetProperty(ask => ask.Note, reason)
            .SetProperty(ask => ask.EndedAt, now), ct) == 1;
    }

    public Task<bool> StoppedAsync(Guid id, CancellationToken ct = default) =>
        db.WorkAsks.AnyAsync(ask => ask.Id == id && ask.Code == IAskStore.Stopped, ct);

    public async Task<bool> DecideAsync(Guid workId, Guid id, AskOutcome outcome, CancellationToken ct = default) =>
        await db.WorkAsks.Where(ask => ask.Id == id && ask.WorkId == workId && ask.State == AskState.Ready && ask.Changes != "[]")
            .ExecuteUpdateAsync(set => set.SetProperty(ask => ask.Outcome, outcome), ct) == 1;

    private Ask Read(WorkAskRecord ask)
    {
        var over = ask.State == AskState.Working && ask.AliveUntil < clock.GetUtcNow();
        return new(ask.Id, ask.Kind, over ? AskState.Failed : ask.State, over ? null : ask.Step, ask.Brief, ask.Model, over ? AskRun.Interrupted : ask.Note,
            over ? "interrupted" : ask.Code, Read<AskQuestion>(ask.Question), Read<AskedFile[]>(ask.Files) ?? [], Read<AskTest>(ask.Test), over ? 0 : ask.Units,
            ask.Outcome, ask.CreatedAt, over ? ask.AliveUntil : ask.EndedAt, Read<AskPicture>(ask.Picture), Read<AskVoice>(ask.Voice), Read<MadeFile[]>(ask.Made));
    }

    private static string Write<T>(T value) => JsonSerializer.Serialize(value, Json);

    private static T? Read<T>(string? json) where T : class => json is null ? null : JsonSerializer.Deserialize<T>(json, Json);
}
