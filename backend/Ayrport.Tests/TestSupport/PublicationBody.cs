using Ayrport.Application.Publishing;

namespace Ayrport.Tests;

internal static class PublicationBody
{
    public static object For(IEditableGame game) => new
    {
        published = true,
        expected = new
        {
            revision = game.MetadataRevision, liveRevision = game.LiveMetadataRevision,
            audience = game.Audience.ToString(), game.ActiveReleaseId
        }
    };
}
