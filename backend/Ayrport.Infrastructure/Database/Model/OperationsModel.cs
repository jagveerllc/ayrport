using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>What the app keeps in step with Accounts, the retention policy, and how often workspaces asked the AI model.</summary>
internal static class OperationsModel
{
    public static void Configure(ModelBuilder model)
    {
        model.AddAccountTables();
        model.AddProfileTables();
        MediaJob.Configure(model);
        model.Entity<FeatureReceipt>(b =>
        {
            b.ToTable("FeatureReceipts");
            b.HasKey(x => x.RequestId);
            b.Property(x => x.RequestId).ValueGeneratedNever();
            b.Property(x => x.Fingerprint).HasMaxLength(64).IsRequired();
            b.Property(x => x.Revision).HasMaxLength(64).IsRequired();
        });
        model.Entity<RetentionPolicyRecord>(b =>
        {
            b.ToTable("RetentionPolicies");
            b.HasKey(x => x.Category);
            b.Property(x => x.Category).HasMaxLength(32).ValueGeneratedNever();
        });
        model.Entity<WorkspaceRetentionRecord>(b =>
        {
            b.ToTable("WorkspaceRetention");
            b.HasKey(x => x.WorkspaceId);
            b.Property(x => x.WorkspaceId).HasMaxLength(64).ValueGeneratedNever();
        });
        model.Entity<AiCallDay>(b =>
        {
            b.ToTable("AiCallDays");
            b.HasKey(x => new { x.WorkspaceId, x.Day });
            b.Property(x => x.WorkspaceId).HasMaxLength(64);
        });
    }
}
