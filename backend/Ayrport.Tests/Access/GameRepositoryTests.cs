using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

public sealed class GameRepositoryTests
{
    [Theory]
    [InlineData("play", "game")]
    [InlineData("read", "story")]
    public async Task Public_access_tracks_validation_of_the_active_release_and_hiding(string action, string category)
    {
        const string workspaceId = "ws_creator";
        var gameId = Guid.NewGuid();
        var releaseId = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<AyrportDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AyrportDbContext(options);
        var now = DateTimeOffset.UtcNow;
        var game = new GameRecord
        {
            Id = gameId, WorkspaceId = workspaceId, Slug = "adventure", Title = "Adventure",
            Description = "Explore", Audience = GameAudience.Public, IsPublished = true,
            ActiveReleaseId = releaseId, MetadataRevision = 1, CreatedAt = now, UpdatedAt = now
        };
        var release = new GameReleaseRecord
        {
            Id = releaseId, GameId = gameId, Sha256 = new string('a', 64), StorageKey = "release/1",
            ArtifactJson = new ArtifactProfile(action, [category], [], [], []).ToJson(),
            IsValidated = true, CreatedAt = now, ValidatedAt = now
        };
        db.Games.Add(game);
        db.GameReleases.Add(release);
        await db.SaveChangesAsync();

        var repository = new GameRepository(db, db.People(), ExampleLabels.Catalog, new(() => false));
        var live = await repository.GetAsync(gameId);
        Assert.NotNull(live);
        Assert.True(live.Access.HasValidatedRelease);
        Assert.Equal(PublicationKinds.Game, live.Kind);
        Assert.NotNull(live.Artifact);
        Assert.Equal(action, live.Artifact.Action);
        Assert.Equal(category, Assert.Single(live.Artifact.Categories));
        Assert.Null(live.Work);
        game.Title = "Draft title";
        release.IsValidated = false;
        await db.SaveChangesAsync();
        var draft = await repository.GetAsync(gameId, current: true);
        var previous = await repository.GetAsync(gameId);
        Assert.NotNull(previous);
        Assert.NotNull(draft);
        Assert.False(previous.Access.HasValidatedRelease);
        Assert.False(draft.Access.HasValidatedRelease);
        Assert.Equal("Adventure", previous.Title);
        Assert.Equal("Draft title", draft.Title);
        Assert.Null(draft.Artifact);
        Assert.Null(previous.Artifact);
        release.IsValidated = true;
        game.MetadataRevision = game.LiveMetadataRevision = 2;
        game.HiddenAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        var access = (await repository.GetAsync(gameId, current: true))!.Access;
        Assert.True(access.IsHidden);
        Assert.True(access.HasValidatedRelease);
        game.ActiveReleaseId = null;
        await db.SaveChangesAsync();
        Assert.False((await repository.GetAsync(gameId))?.Access.HasValidatedRelease);
    }
}
