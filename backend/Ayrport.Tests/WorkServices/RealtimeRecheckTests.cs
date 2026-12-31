using Ayrport.Api.WorkServices;
using Ayrport.Application.Access;
using Ayrport.Application.WorkServices;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.WorkServices;

/// <summary>
/// A live socket rechecks access and room membership at most once per <see cref="WorkRealtimeRelay.MembershipRecheck"/>
/// rather than for every event it sends and receives (each check is a control-plane call with a control plane), and
/// still ends at its first event after that interval once access is gone. A check never holds up the work's events while the
/// last one still counts.
/// </summary>
public sealed class RealtimeRecheckTests
{
    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_socket_rechecks_access_at_most_once_per_interval_and_still_fails_closed(bool lateAnswer)
    {
        var checks = new AccessChecks();
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        TestAccounts? accounts = null;
        await using var people = await LiveRooms.StartAsync(services => services.AddSingleton<TimeProvider>(clock)
            .AddSingleton<IWorkspaceEntitlements>(_ => new CountingEntitlements(accounts!, checks)));
        accounts = people.Accounts;
        var work = await LiveRooms.SeedAsync(people, WorkAudience.Team);
        var host = people.Host("maker");
        var client = host.CreateClient();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var room = (await client.AskAsync(work, "rooms.create")).GetProperty("roomId").GetGuid();
        using var socket = await host.OpenAsync(work, room, await client.TicketAsync(work, room), deadline.Token);
        Assert.Contains("connected", await socket.HearAsync(deadline.Token));

        // Ten events, each relayed back to the sender, and five heartbeats: 15 messages, under 20 a second.
        checks.Reset();
        for (var i = 0; i < 10; i++)
        {
            await socket.SayAsync($"{{\"type\":\"event\",\"data\":{{\"n\":{i}}}}}", deadline.Token);
            if (i % 2 == 0) await socket.SayAsync("{\"type\":\"ping\"}", deadline.Token);
        }
        for (var i = 0; i < 10; i++)
            Assert.Equal(i, (await socket.HearJsonAsync(deadline.Token)).GetProperty("data").GetProperty("n").GetInt32());
        Assert.True(checks.Count <= 2, $"{checks.Count} access checks within one interval");

        // Texts and numbers arrive as the work wrote them.
        await socket.SayAsync("""{"type":"event","data":{"text":"\u00e4 \ud83c\udf19 🌙","n":1.10}}""", deadline.Token);
        var whole = (await socket.HearJsonAsync(deadline.Token)).GetProperty("data");
        Assert.Equal(("ä 🌙 🌙", "1.10"), (whole.GetProperty("text").GetString(), whole.GetProperty("n").GetRawText()));

        // The next check starts while the last one still counts, so an answer that takes long holds up no event.
        var connectedAt = clock.Now;
        clock.Now += WorkRealtimeRelay.MembershipRecheck / 2 + TimeSpan.FromMilliseconds(200);
        var recheck = checks.HoldNextCheck();
        for (var i = 20; i < 25; i++)
        {
            await socket.SayAsync($"{{\"type\":\"event\",\"data\":{{\"n\":{i}}}}}", deadline.Token);
            Assert.Contains($"\"n\":{i}", await socket.HearAsync(deadline.Token));
        }
        // Delivery can finish before the background query reaches the entitlement service.
        // Synchronize on that call, keeping its answer blocked through the whole burst.
        await recheck.Started.Task.WaitAsync(deadline.Token);
        Assert.Equal(1, checks.Count);
        if (lateAnswer)
        {
            // Even a successful answer expires five seconds after the check began.
            clock.Now += WorkRealtimeRelay.MembershipRecheck;
            recheck.Answer.SetResult();
        }
        else
        {
            // Cross the original deadline. This event requires the new check to have succeeded.
            clock.Now = connectedAt + WorkRealtimeRelay.MembershipRecheck;
            recheck.Answer.SetResult();
            await socket.SayAsync("{\"type\":\"event\",\"data\":{\"n\":25}}", deadline.Token);
            Assert.Contains("\"n\":25", await socket.HearAsync(deadline.Token));

            // After access is revoked and that check expires, the next event must close the socket.
            await using var db = people.Db();
            await db.Works.Where(g => g.Id == work)
                .ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, clock.Now), deadline.Token);
            clock.Now += WorkRealtimeRelay.MembershipRecheck;
            await socket.SayAsync("{\"type\":\"event\",\"data\":{\"n\":99}}", deadline.Token);
        }
        await Assert.ThrowsAnyAsync<Exception>(() => socket.HearAsync(deadline.Token));
        Assert.False(deadline.IsCancellationRequested, "The socket must close before the test times out.");
    }

    /// <summary>
    /// 20 events a second for as long as the player likes, with the stalls of a phone network, which delivers everything it
    /// held at once.
    /// </summary>
    [Theory]
    [InlineData(10, 1.2)]
    [InlineData(15, 2)]
    [InlineData(20, 0)]
    [InlineData(20, 1.5)]
    public void Ordinary_play_loses_no_event(int perSecond, double stallSeconds)
    {
        var start = new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
        var allowance = new WorkRealtimeRelay.Allowance(start);
        for (var i = 1; i <= perSecond * 120; i++)
        {
            var sent = (double)i / perSecond;
            // Every 20 seconds the network holds what is sent, and then delivers it together.
            var held = sent % 20 < stallSeconds ? Math.Floor(sent / 20) * 20 + stallSeconds : sent;
            var now = start.AddSeconds(held);
            Assert.True(allowance.Take(now), $"Event {i} was dropped.");
            Assert.False(allowance.Flooded(now));
        }
    }

    [Fact]
    public void A_flood_is_cut_to_the_rate_and_then_ends_the_connection()
    {
        var start = new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
        var allowance = new WorkRealtimeRelay.Allowance(start);
        var (delivered, seconds) = (0, 0d);
        for (var i = 1; !allowance.Flooded(start.AddSeconds(seconds)); i++)
        {
            seconds = i / 100d;
            if (allowance.Take(start.AddSeconds(seconds))) delivered++;
            Assert.True(seconds < 60, "The flood never ends.");
        }
        Assert.InRange(seconds, WorkRooms.FloodLimit.TotalSeconds, WorkRooms.FloodLimit.TotalSeconds + 2);
        Assert.InRange(delivered, 1, WorkRooms.EventBurst + (seconds + 1) * WorkRooms.MaxEventsPerSecond);

        // A peak that ends in time is forgotten.
        var passing = new WorkRealtimeRelay.Allowance(start);
        for (var i = 0; i < 200; i++) passing.Take(start);
        Assert.True(passing.Take(start.AddSeconds(5)));
        Assert.False(passing.Flooded(start.AddSeconds(30)));
    }

    private sealed class AccessChecks
    {
        private int count;
        public int Count => Volatile.Read(ref count);
        public void Increment() => Interlocked.Increment(ref count);

        public sealed class HeldCheck
        {
            public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private HeldCheck? held;
        public HeldCheck? Pending => Volatile.Read(ref held);

        public HeldCheck HoldNextCheck()
        {
            Reset();
            var check = new HeldCheck();
            Volatile.Write(ref held, check);
            return check;
        }

        public void Reset() => Interlocked.Exchange(ref count, 0);
    }

    /// <summary>Counts entitlement lookups, the part of an access check a control plane answers.</summary>
    private sealed class CountingEntitlements(IWorkspaceEntitlements inner, AccessChecks checks) : IWorkspaceEntitlements
    {
        public async Task<PublishingEntitlement?> GetAsync(string workspaceId, CancellationToken cancellationToken = default)
        {
            checks.Increment();
            if (checks.Pending is { } check)
            {
                check.Started.TrySetResult();
                await check.Answer.Task.WaitAsync(cancellationToken);
            }
            return await inner.GetAsync(workspaceId, cancellationToken);
        }
    }
}
