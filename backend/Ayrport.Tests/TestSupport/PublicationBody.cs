using Ayrport.Application.Publishing;

namespace Ayrport.Tests;

internal static class PublicationBody
{
    public static object For(IEditableWork work) => new { published = true, stateToken = StateTokens.Of(work) };
}
