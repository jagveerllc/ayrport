using Ayrport.Application.Ai;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>How often a workspace asked the AI model on a day (UTC). Only a number: not who asked, or what.</summary>
public sealed class AiCallDay
{
    public required string WorkspaceId { get; init; }
    public DateOnly Day { get; init; }
    public int Calls { get; init; }
}

/// <inheritdoc cref="IAiCallCounter"/>
public sealed class AiCallCounter(AyrportDbContext db) : IAiCallCounter
{
    // One statement: of two requests at once, only one can be the day's last.
    public async Task<bool> CountAsync(string workspaceId, DateOnly day, int most, CancellationToken ct = default) =>
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "AiCallDays" ("WorkspaceId", "Day", "Calls") VALUES ({workspaceId}, {day}, 1)
            ON CONFLICT ("WorkspaceId", "Day") DO UPDATE SET "Calls" = "AiCallDays"."Calls" + 1
            WHERE "AiCallDays"."Calls" < {most}
            """, ct) > 0;

    public Task ForgetAsync(string workspaceId, DateOnly day, CancellationToken ct = default) =>
        db.AiCallDays.Where(d => d.WorkspaceId == workspaceId && d.Day == day && d.Calls > 0)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.Calls, d => d.Calls - 1), ct);
}
