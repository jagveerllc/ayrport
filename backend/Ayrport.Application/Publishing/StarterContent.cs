using System.Text.Json;
using Ayrport.Application.Works;

namespace Ayrport.Application.Publishing;

/// <summary>What a new title's project starts with. It must be something to go on from, and must not borrow another title's assets.</summary>
public static class StarterContent
{
    public static bool Valid(JsonElement initial) =>
        ArtifactProject.CompilerFor(initial) is not null &&
        ArtifactProject.MatchesFiles(initial, []);
}
