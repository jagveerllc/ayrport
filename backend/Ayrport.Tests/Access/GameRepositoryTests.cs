using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

public sealed class GameRepositoryTests
{
    [Theory]
    [InlineData(PublicationKinds.Game)]
    [InlineData(PublicationKinds.Story)]
    public async Task Public_access_tracks_validation_of_the_active_release_and_hiding(string kind)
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
            Kind = kind,
            Work = kind == PublicationKinds.Story ? new WorkMetadata
            {
                Author = "N. Lane", Language = "en", Minutes = 6,
                Accessibility = ["Silent reading", "Keyboard controls"]
            } : null,
            Id = gameId, WorkspaceId = workspaceId, Slug = "adventure", Title = "Adventure",
            Description = "Explore", Audience = GameAudience.Public, IsPublished = true,
            ActiveReleaseId = releaseId, MetadataRevision = 1, CreatedAt = now, UpdatedAt = now
        };
        var release = new GameReleaseRecord
        {
            Id = releaseId, GameId = gameId, Sha256 = new string('a', 64), StorageKey = "release/1",
            IsValidated = true, CreatedAt = now, ValidatedAt = now
        };
        db.Games.Add(game);
        db.GameReleases.Add(release);
        await db.SaveChangesAsync();

        var repository = new GameRepository(db, db.People(), ExampleLabels.Catalog, new(() => false));
        var live = await repository.GetAsync(gameId);
        Assert.NotNull(live);
        Assert.True(live.Access.HasValidatedRelease);
        Assert.Equal(kind, live.Kind);
        if (kind == PublicationKinds.Story)
        {
            Assert.NotNull(live.Work);
            Assert.Equal(["Silent reading", "Keyboard controls"], live.Work.Accessibility);
            game.Work = game.Work! with { Author = "Draft author", Accessibility = ["Reduced motion"] };
        }
        else
            Assert.Null(live.Work);
        release.IsValidated = false;
        await db.SaveChangesAsync();
        var draft = await repository.GetAsync(gameId, current: true);
        var previous = await repository.GetAsync(gameId);
        Assert.NotNull(previous);
        Assert.NotNull(draft);
        Assert.False(previous.Access.HasValidatedRelease);
        Assert.Equal(kind, draft.Kind);
        if (kind == PublicationKinds.Story)
        {
            Assert.NotNull(draft.Work);
            Assert.NotNull(previous.Work);
            Assert.Equal("Draft author", draft.Work.Author);
            Assert.Equal(["Reduced motion"], draft.Work.Accessibility);
            Assert.Equal("N. Lane", previous.Work.Author);
            Assert.Equal(["Silent reading", "Keyboard controls"], previous.Work.Accessibility);
        }
        else
            Assert.Null(draft.Work);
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
