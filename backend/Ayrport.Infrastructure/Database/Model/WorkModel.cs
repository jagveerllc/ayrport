using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>A work and its pictures.</summary>
internal static class WorkModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<WorkRecord>(b =>
        {
            b.ToTable("Works");
            b.Ignore(x => x.Content);
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.WorkspaceId).HasMaxLength(64);
            b.Property(x => x.Slug).HasMaxLength(120);
            // What the format allows was checked with the file, so its words have no other limit here.
            b.Property(x => x.ContentAudience).HasMaxLength(16);
            b.Property(x => x.Layout).HasMaxLength(16);
            b.Property(x => x.Color).HasMaxLength(7);
            b.Property(x => x.CoverSha256).HasMaxLength(64);
            b.Property(x => x.Audience).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.SupportUrl).HasMaxLength(SupportLink.MaxLength);
            b.Property(x => x.CreatorProduct).HasMaxLength(128);
            b.HasIndex(x => new { x.FirstPublishedAt, x.Id })
                .HasFilter("\"IsPublished\" AND \"Audience\" = 'Public' AND \"RetiredAt\" IS NULL");
            b.Property<uint>("xmin").IsRowVersion();
            // Its page is at its maker's name and this one.
            b.HasIndex(x => new { x.WorkspaceId, x.Slug }).IsUnique();
            // The title that a file belongs to. A deleted title gives its file's ID back.
            b.HasIndex(x => new { x.WorkspaceId, x.FileId }).IsUnique()
                .HasFilter("\"FileId\" IS NOT NULL AND \"RetiredAt\" IS NULL");
            b.HasIndex(x => new { x.WorkspaceId, x.UpdatedAt });
            b.HasIndex(x => new { x.Audience, x.IsPublished });
            // The public catalog's order over its candidates (WorkRepository.ListCatalogCandidatesAsync).
            b.HasIndex(x => new { x.UpdatedAt, x.Id }).IsDescending(true, true)
                .HasFilter("\"IsPublished\" AND \"Audience\" = 'Public' AND \"RetiredAt\" IS NULL")
                .HasDatabaseName("IX_Works_PublicCatalog");
        });
        model.Entity<WorkMediaRecord>(b =>
        {
            b.ToTable("WorkMedia", table => table.HasCheckConstraint("CK_WorkMedia_Owner",
                "(\"WorkId\" IS NULL) <> (\"CollectionId\" IS NULL)"));
            b.HasIndex(x => x.PendingVersionId).HasFilter("\"PendingVersionId\" IS NOT NULL AND \"DeletedAt\" IS NULL");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.SourceFormat).HasConversion<string>().HasMaxLength(8).IsRequired();
            b.Property(x => x.AltText).HasMaxLength(WorkMediaLimits.MaxAltText).IsRequired();
            b.Property(x => x.Caption).HasMaxLength(WorkMediaLimits.MaxCaption);
            b.Property(x => x.ErrorCode).HasMaxLength(64);
            b.Property(x => x.SourceSha256).HasMaxLength(64).IsRequired();
            b.Property(x => x.CreatedBySubject).HasMaxLength(256).IsRequired();
            // A change racing the worker's commit (or another editor) fails instead of altering visible media
            // without a revision bump.
            b.Property<uint>("xmin").IsRowVersion();
            // Stored files outlive rows only through the cleanup worker, so a work can't silently drop them.
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.WorkId, x.Kind, x.Position });
            b.HasIndex(x => x.CollectionId).HasFilter("\"CollectionId\" IS NOT NULL AND \"DeletedAt\" IS NULL");
            b.HasIndex(x => new { x.Status, x.CreatedAt });
            b.HasIndex(x => x.DeletedAt).HasFilter("\"DeletedAt\" IS NOT NULL");
        });
        model.Entity<WorkMediaRenditionRecord>(b =>
        {
            b.ToTable("WorkMediaRenditions");
            b.HasKey(x => new { x.MediaId, x.Name });
            b.Property(x => x.Name).HasMaxLength(16).IsRequired();
            b.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            b.HasOne<WorkMediaRecord>().WithMany().HasForeignKey(x => x.MediaId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
