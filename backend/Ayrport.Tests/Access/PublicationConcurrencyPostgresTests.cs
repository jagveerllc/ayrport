using System.Net;
using System.Net.Http.Json;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Access;

public sealed class PublicationConcurrencyPostgresTests
{
    [PostgresFact]
    public async Task A_title_hidden_while_it_is_being_published_stays_hidden_and_unpublished()
    {
        var connection = PostgresFactAttribute.ServerConnectionString;
        var barrier = new PublicationBarrier();
        var accounts = new TestAccounts();
        var workspaceId = accounts.Personal("publisher");
        accounts.Publish(workspaceId);
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseTestAccounts(accounts);
            builder.UseTestSubject("publisher");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Database"] = connection, ["Database:Migrate"] = "skip",
                ["Storage:Mode"] = "disabled", ["Processing:Mode"] = "disabled",
                ["WorkDelivery:Enabled"] = "false"
            }));
            builder.ConfigureServices(services => services.AddDbContext<AyrportDbContext>(options =>
                options.AddInterceptors(barrier)));
        });
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        Assert.Equal(new Npgsql.NpgsqlConnectionStringBuilder(connection).Database, db.Database.GetDbConnection().Database);
        await db.Database.MigrateAsync();
        var workId = await PlayableWorks.SeedAsync(db, workspaceId, WorkAudience.Public, published: false);
        try
        {
            var publish = client.PutAsJsonAsync($"/api/workspaces/{workspaceId}/works/{workId}/publication",
                PublicationBody.For(db.Works.Local.Single(g => g.Id == workId)));
            try
            {
                await Task.WhenAny(publish, barrier.Started.Task).WaitAsync(TimeSpan.FromSeconds(30));
                Assert.True(barrier.Started.Task.IsCompleted);
                await factory.Services.DecideAsync("title", workId, hidden: true);
            }
            finally
            {
                barrier.Resume.TrySetResult();
            }
            Assert.Equal(HttpStatusCode.Conflict, (await publish).StatusCode);
            var work = await db.Works.AsNoTracking().SingleAsync(g => g.Id == workId);
            Assert.NotNull(work.HiddenAt);
            Assert.False(work.IsPublished);
        }
        finally
        {
            await db.Works.Where(g => g.Id == workId).ExecuteDeleteAsync();
        }
    }

    // Pause the publisher after checking the work but before committing the change.
    private sealed class PublicationBarrier : SaveChangesInterceptor
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<WorkRecord>()
                    .Any(e => e.State == EntityState.Modified && e.Entity.IsPublished))
            {
                Started.TrySetResult();
                await Resume.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            }
            return result;
        }
    }
}
