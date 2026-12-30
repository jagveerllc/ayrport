using System.Text.Json;

namespace Ayrport.Application.Works;

/// <summary>A supported editor document may be unfinished. Only buildable projects can pin a source snapshot.</summary>
public static class GameProject
{
    public static bool Valid(JsonElement project) => ProjectJson.Text(project, "kit") switch
    {
        LanternProject.Compiler => LanternProject.Valid(project),
        EmberProject.Compiler => EmberProject.Valid(project),
        _ => false
    };

    public static bool Buildable(JsonElement project) => CompilerFor(project) != null;

    public static string? CompilerFor(JsonElement project) => ProjectJson.Text(project, "kit") switch
    {
        LanternProject.Compiler when LanternProject.Buildable(project) => LanternProject.Compiler,
        EmberProject.Compiler when EmberProject.Buildable(project) => EmberProject.Compiler,
        _ => null
    };
}
