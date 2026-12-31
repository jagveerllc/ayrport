using Ayrport.Application.Publishing;

namespace Ayrport.Tests;

internal static class PublicationBody
{
    public static object For(IEditableWork work) => new
    {
        published = true,
        expected = new
        {
            revision = work.MetadataRevision, liveRevision = work.LiveMetadataRevision,
            audience = work.Audience.ToString(), work.ActiveReleaseId
        }
    };
}
