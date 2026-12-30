using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>An owner's attestation for one release. Stores the manifest digest, never the source document.</summary>
public sealed class RemixGrant
{
    public Guid Id { get; init; }
    public Guid SourceGameId { get; init; }
    public Guid ReleaseId { get; init; }
    public required string WorkspaceId { get; init; }
    public required string Grantor { get; set; }
    public required string Kind { get; init; }
    public required string Credit { get; set; }
    public required string TermsVersion { get; init; }
    public required string Terms { get; init; }
    public required string Digest { get; init; }
    public required string[] Components { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? WithdrawnAt { get; set; }

    // Serialize new offers with account erasure even when there are no existing grants to lock.
    public static Task LockGrantorAsync(AyrportDbContext db, string subject, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"remix:" + subject}, 0))", ct);

    internal static void Configure(ModelBuilder model)
    {
        model.Entity<RemixGrant>(b =>
        {
            b.ToTable("RemixGrants");
            b.HasKey(g => g.Id);
            b.Property(g => g.Id).ValueGeneratedNever();
            b.Property(g => g.WorkspaceId).HasMaxLength(64);
            b.Property(g => g.Grantor).HasMaxLength(256);
            b.Property(g => g.Kind).HasMaxLength(8);
            b.Property(g => g.Credit).HasMaxLength(120);
            b.Property(g => g.Digest).HasMaxLength(64);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(g => g.SourceGameId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(g => g.SourceGameId).IsUnique().HasFilter("\"WithdrawnAt\" IS NULL");
            b.HasIndex(g => g.CreatedAt).HasFilter("\"WithdrawnAt\" IS NULL");
        });
        model.Entity<RemixCopy>(b =>
        {
            b.ToTable("RemixCopies");
            b.HasKey(c => c.GameId);
            b.Property(c => c.GameId).ValueGeneratedNever();
            b.Property(c => c.WorkspaceId).HasMaxLength(64);
            b.Property(c => c.Recipient).HasMaxLength(256);
            b.Property(c => c.Grantor).HasMaxLength(256);
            b.Property(c => c.Credit).HasMaxLength(120);
            b.Property(c => c.Digest).HasMaxLength(64);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(c => c.GameId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(c => new { c.Recipient, c.RequestId }).IsUnique();
            b.HasIndex(c => new { c.SourceGameId, c.ReleaseId });
        });
    }
}

/// <summary>The accepted grant belongs to the new title. Its credit and restrictions outlive the source and offer.</summary>
public sealed class RemixCopy
{
    public Guid GameId { get; init; }
    public required string WorkspaceId { get; init; }
    public required string Recipient { get; init; }
    public Guid RequestId { get; init; }
    public Guid GrantId { get; init; }
    public required string Grantor { get; init; }
    public Guid SourceGameId { get; init; }
    public Guid ReleaseId { get; init; }
    public required string Credit { get; init; }
    public required string Digest { get; init; }
    public required string TermsVersion { get; init; }
    public required string Terms { get; init; }
    public required string[] Components { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}
