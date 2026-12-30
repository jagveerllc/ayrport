using System.Text.Json;

namespace Ayrport.Application.Works;

/// <summary>A supported editor document may be unfinished. Only buildable projects can pin a source snapshot.</summary>
public static class GameProject
{
    private static string? Kit(JsonElement project)
    {
        try { return ProjectJson.Text(project, "kit"); }
        catch (InvalidOperationException) { return null; }
    }

    public static bool Valid(JsonElement project) => Kit(project) switch
    {
        ArtifactProject.Kit => ArtifactProject.Valid(project),
        LanternProject.Compiler => LanternProject.Valid(project),
        EmberProject.Compiler => EmberProject.Valid(project),
        _ => false
    };

    public static bool Buildable(JsonElement project) => CompilerFor(project) != null;

    public static string? CompilerFor(JsonElement project) => Kit(project) switch
    {
        ArtifactProject.Kit => ArtifactProject.CompilerFor(project),
        LanternProject.Compiler when LanternProject.Buildable(project) => LanternProject.Compiler,
        EmberProject.Compiler when EmberProject.Buildable(project) => EmberProject.Compiler,
        _ => null
    };
}
