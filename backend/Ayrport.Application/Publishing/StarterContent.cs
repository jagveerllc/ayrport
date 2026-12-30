using System.Text.Json;
using Ayrport.Application.Works;

namespace Ayrport.Application.Publishing;

/// <summary>A starter must work before the first upload and must not borrow another title's assets.</summary>
public static class StarterContent
{
    public static bool Valid(string kind, JsonElement initial) =>
        kind == PublicationKinds.Game && ArtifactProject.CompilerFor(initial) is not null &&
        ArtifactProject.MatchesFiles(initial, []);
}
