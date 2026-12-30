using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// A small, private, short-lived job. PostgreSQL stores the bounded inputs and candidate alongside their
/// reservation so that even a crash between upload and completion cannot strand a file or leak quota.
/// </summary>
public sealed class MediaJob
{
    public Guid Id { get; init; }
    public required string Subject { get; init; }
    public required string WorkspaceId { get; init; }
    public Guid GameId { get; init; }
    public required string Operation { get; init; }
    public required string Model { get; init; }
    public required string Notice { get; init; }
    // The clip receipt survives disposal of the private bytes, for the job's metadata retention period.
    public string? Voice { get; init; }
    public string? Language { get; init; }
    public double? Pace { get; init; }
    public DateTimeOffset? RightsApprovedAt { get; init; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public string? TranscriptSha256 { get; set; }
    public string? CandidateSha256 { get; set; }
    public string State { get; set; } = "reserved";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public bool Dispatched { get; set; }
    public long Bytes { get; set; }
    public string? Prompt { get; set; }
    public byte[]? Source { get; set; }
    public byte[]? Mask { get; set; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public byte[]? Candidate { get; set; }

    public void Discard(string state)
    {
        State = state;
        LeaseId = null;
        LeaseUntil = null;
        Prompt = null;
        Source = Mask = Candidate = null;
        Bytes = 0;
    }

    internal static void Configure(ModelBuilder model)
    {
        model.Entity<MediaJob>(b =>
        {
            b.ToTable("MediaJobs");
            b.HasKey(x => x.Id);
            b.Property(x => x.Voice).HasMaxLength(64);
            b.Property(x => x.Language).HasMaxLength(35);
            b.Property(x => x.TranscriptSha256).HasMaxLength(64);
            b.Property(x => x.CandidateSha256).HasMaxLength(64);
            b.HasIndex(x => new { x.Subject, x.GameId, x.CreatedAt });
            b.HasIndex(x => new { x.WorkspaceId, x.Bytes });
            b.HasIndex(x => new { x.State, x.CreatedAt });
            b.HasIndex(x => x.ExpiresAt);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MediaCharge>(b =>
        {
            b.ToTable("MediaCharges");
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.Request).IsUnique();
            b.HasIndex(x => x.CreatedAt);
            b.HasIndex(x => x.Until);
        });
    }

    internal static Task<long> RetainedBytesAsync(AyrportDbContext db, string workspaceId, CancellationToken ct) =>
        db.Set<MediaJob>().Where(x => x.WorkspaceId == workspaceId).SumAsync(x => x.Bytes, ct);

    public static async Task<int> SweepAsync(AyrportDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        // A timed-out dispatch has an unknown charge. A timed-out claim before dispatch is reclaimable.
        var jobs = db.Set<MediaJob>();
        var discarded = await jobs.Where(j => j.Bytes > 0 &&
                (j.ExpiresAt <= now || j.State == "running" && j.Dispatched && j.LeaseUntil <= now))
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.State, j => j.State == "running" && j.Dispatched ? "uncertain" : "expired")
                .SetProperty(j => j.Prompt, (string?)null).SetProperty(j => j.Source, (byte[]?)null)
                .SetProperty(j => j.Mask, (byte[]?)null).SetProperty(j => j.Candidate, (byte[]?)null)
                .SetProperty(j => j.Bytes, 0L).SetProperty(j => j.LeaseId, (Guid?)null)
                .SetProperty(j => j.LeaseUntil, (DateTimeOffset?)null), ct);
        // When the gateway is off, the worker cannot release never-dispatched reservations.
        await db.Set<MediaCharge>().Where(c => c.Until <= now && !c.Unconfirmed &&
                jobs.Any(j => j.Id == c.Id && j.State == "expired" && !j.Dispatched))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CostMicros, 0L)
                .SetProperty(c => c.Until, (DateTimeOffset?)null), ct);
        var cutoff = now.AddDays(-30);
        discarded += await jobs.Where(j => j.CreatedAt < cutoff).ExecuteDeleteAsync(ct);
        // Keep a disputed bill until the gateway is reconciled, without raw job metadata. The
        // workspace hash is only needed for the current day's cap. Account erasure clears Person.
        var old = db.Set<MediaCharge>().Where(c => c.CreatedAt < cutoff);
        await old.Where(c => c.Unconfirmed && c.Workspace != null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Workspace, (string?)null), ct);
        return discarded + await old.Where(c => !c.Unconfirmed).ExecuteDeleteAsync(ct);
    }
}

/// <summary>
/// Independent of the job. Deleting a title must not buy a second allowance. Outstanding charges are
/// reconciled against the gateway by Id. Neither the prompt nor any content enters this ledger.
/// </summary>
public sealed class MediaCharge
{
    public Guid Id { get; init; }
    public required string Request { get; init; }
    public string? Person { get; set; }
    public string? Workspace { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? Until { get; set; }
    public bool Unconfirmed { get; set; }
    public long CostMicros { get; set; }

    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
